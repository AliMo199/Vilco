// Backs up the database and files of the Docker services, proves that a backup can be restored, and restores it.
//
//   node scripts/backup.mjs create [folder]      default folder: .local/backups/<time>
//   node scripts/backup.mjs verify <folder>      restores into a temporary database and storage, then removes both
//   node scripts/backup.mjs restore <folder> --yes   replaces the current data. Stop Vilco first.
//
// Backups contain everything that users uploaded, without encryption. Keep them where only you can read them.
import { spawnSync } from "node:child_process";
import { createHash, randomBytes } from "node:crypto";
import { closeSync, createReadStream, existsSync, mkdirSync, openSync, readFileSync, writeFileSync } from "node:fs";
import { join, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { loadEnv } from "./load-env.mjs";
import { getObject } from "./s3-get.mjs";

const root = fileURLToPath(new URL("..", import.meta.url));
const project = process.env.VILCO_COMPOSE_PROJECT ?? "vilco";
const volume = `${project}_minio-data`;
const databaseFile = "database.bak";
const objectsFile = "objects.tar";
const minioImage = /image: (cgr\.dev\S+minio\S+)/.exec(readFileSync(join(root, "compose.yaml"), "utf8"))[1];

function docker(args, options = {}) {
  const result = spawnSync("docker", args, { cwd: root, encoding: "utf8", maxBuffer: 64 * 1024 * 1024, ...options });
  if (result.status !== 0) {
    throw new Error(`docker ${args.slice(0, 3).join(" ")} failed: ${result.stderr || result.stdout || "see above"}`);
  }
  return result.stdout;
}

const compose = (...args) => docker(["compose", "-p", project, ...args]);

/** Returns rows as arrays of texts. */
function sql(query, database = "master") {
  const command =
    '/opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -b -h -1 -W -s "|" -d "$0" -i /dev/stdin';
  const output = docker(["compose", "-p", project, "exec", "-T", "sqlserver", "bash", "-c", command, database], {
    input: `SET NOCOUNT ON;\n${query}\n`,
  });
  return output.split(/\r?\n/).filter((line) => line.trim() !== "").map((line) => line.split("|"));
}

/** Runs a little Python with the storage volume, because the MinIO image has no shell. */
function withVolume(name, access, code, stdio) {
  const args = ["run", "--rm", "-i", "--network", "none", "--user", "0", "-v", `${name}:/data:${access}`];
  docker([...args, "--entrypoint", "python", "vilco-services", "-c", code], { stdio, encoding: undefined });
}

async function hashFile(path) {
  const hash = createHash("sha256");
  for await (const part of createReadStream(path)) {
    hash.update(part);
  }
  return hash.digest("hex");
}

function countRows(database) {
  const query = `
    SELECT t.name, SUM(p.rows) FROM sys.tables t JOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
    GROUP BY t.name ORDER BY t.name;`;
  return Object.fromEntries(sql(query, database).map(([name, rows]) => [name, Number(rows)]));
}

function restoreDatabase(folder, database) {
  const file = `/var/opt/mssql/data/restore-${randomBytes(4).toString("hex")}.bak`;
  compose("cp", join(folder, databaseFile), `sqlserver:${file}`);
  try {
    docker(["compose", "-p", project, "exec", "-T", "-u", "0", "sqlserver", "chown", "mssql", file]);
    const files = sql(`RESTORE FILELISTONLY FROM DISK = '${file}';`);
    const moves = files.map(([name, , type], index) =>
      `MOVE '${name}' TO '/var/opt/mssql/data/${database}_${index}.${type === "L" ? "ldf" : "mdf"}'`);
    sql(`RESTORE DATABASE [${database}] FROM DISK = '${file}' WITH CHECKSUM, REPLACE, ${moves.join(", ")};`);
  } finally {
    compose("exec", "-T", "-u", "0", "sqlserver", "rm", "-f", file);
  }
}

function restoreObjects(folder, target) {
  const input = openSync(join(folder, objectsFile), "r");
  try {
    const code = "import sys,tarfile; tarfile.open(fileobj=sys.stdin.buffer, mode='r|').extractall('/data', filter='tar')";
    withVolume(target, "rw", code, [input, "ignore", "inherit"]);
  } finally {
    closeSync(input);
  }
}

async function readManifest(folder) {
  const manifest = JSON.parse(readFileSync(join(folder, "manifest.json"), "utf8"));
  for (const [name, expected] of Object.entries(manifest.files)) {
    if ((await hashFile(join(folder, name))) !== expected) {
      throw new Error(`${name} is damaged.`);
    }
  }
  return manifest;
}

async function create(folder) {
  if (existsSync(folder)) {
    throw new Error(`${folder} already exists.`);
  }
  mkdirSync(folder, { recursive: true });
  const file = `/var/opt/mssql/data/backup-${randomBytes(4).toString("hex")}.bak`;
  try {
    // The database goes first. Files that arrive later are extra, while a missing file would be a loss.
    sql(`BACKUP DATABASE [Vilco] TO DISK = '${file}' WITH COPY_ONLY, CHECKSUM, COMPRESSION, INIT;`);
    compose("cp", `sqlserver:${file}`, join(folder, databaseFile));
  } finally {
    compose("exec", "-T", "-u", "0", "sqlserver", "rm", "-f", file);
  }

  // Storage pauses for a moment, so that no file is copied half written.
  compose("stop", "minio");
  const output = openSync(join(folder, objectsFile), "wx");
  try {
    const code = "import sys,tarfile; t=tarfile.open(fileobj=sys.stdout.buffer, mode='w|'); t.add('/data', arcname='.'); t.close()";
    withVolume(volume, "ro", code, ["ignore", output, "inherit"]);
  } finally {
    closeSync(output);
    compose("start", "minio");
  }

  const files = {};
  for (const name of [databaseFile, objectsFile]) {
    files[name] = await hashFile(join(folder, name));
  }
  const manifest = { createdAtUtc: new Date().toISOString(), files };
  writeFileSync(join(folder, "manifest.json"), `${JSON.stringify(manifest, null, 2)}\n`);
  console.log(`Backup written to ${folder}. Check it with: node scripts/backup.mjs verify "${folder}"`);
}

async function verify(folder) {
  await readManifest(folder);
  const suffix = randomBytes(4).toString("hex");
  const [database, copy, container] = [`VilcoVerify_${suffix}`, `vilco-verify-${suffix}`, `vilco-verify-${suffix}`];
  const accessKey = "verify";
  const secretKey = randomBytes(16).toString("hex");
  try {
    restoreDatabase(folder, database);
    sql(`DBCC CHECKDB ([${database}]) WITH NO_INFOMSGS;`);
    const rows = Object.values(countRows(database)).reduce((sum, count) => sum + count, 0);

    docker(["volume", "create", copy]);
    restoreObjects(folder, copy);
    docker([
      "run", "-d", "--name", container, "-p", "127.0.0.1::9000", "-v", `${copy}:/data`,
      "-e", `MINIO_ROOT_USER=${accessKey}`, "-e", `MINIO_ROOT_PASSWORD=${secretKey}`, minioImage, "server", "/data",
    ]);
    const url = `http://${docker(["port", container, "9000"]).trim().split("\n")[0]}`;
    const storage = { url, bucket: loadEnv().Storage__S3__Bucket ?? "vilco", accessKey, secretKey };
    for (let second = 0; second < 30; second += 1) {
      try {
        await getObject(storage, "none");
        break;
      } catch {
        await new Promise((done) => setTimeout(done, 1000));
      }
    }

    const objects = sql(
      `SELECT StorageKey, Sha256 FROM DesignAssets WHERE DeletedAtUtc IS NULL
       UNION ALL SELECT ArchiveKey, ArchiveSha256 FROM GenerationJobs WHERE ArchiveKey IS NOT NULL
       UNION ALL SELECT v.StorageKey, '-' FROM DesignAssetVariants v JOIN DesignAssets a ON a.Id = v.AssetId WHERE a.DeletedAtUtc IS NULL
       UNION ALL SELECT StorageKey, '-' FROM BlueprintVersions
       UNION ALL SELECT ArchiveKey, ArchiveSha256 FROM CodeVersions
       UNION ALL SELECT PatchKey, '-' FROM CodeChanges WHERE PatchKey IS NOT NULL;`,
      database,
    );
    const problems = [];
    for (const [key, expected] of objects) {
      const content = await getObject(storage, key);
      if (content === null) {
        problems.push(`missing: ${key}`);
      } else if (expected !== "-" && createHash("sha256").update(content).digest("hex") !== expected) {
        problems.push(`changed: ${key}`);
      }
    }
    if (problems.length > 0) {
      throw new Error(`${problems.length} of ${objects.length} files have problems:\n${problems.slice(0, 20).join("\n")}`);
    }
    console.log(`The backup can be restored: ${rows} rows and ${objects.length} files checked.`);
  } finally {
    spawnSync("docker", ["rm", "-f", container]);
    spawnSync("docker", ["volume", "rm", "-f", copy]);
    sql(`IF DB_ID('${database}') IS NOT NULL DROP DATABASE [${database}];`);
  }
}

async function restore(folder) {
  await readManifest(folder);
  sql("IF DB_ID('Vilco') IS NOT NULL ALTER DATABASE [Vilco] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;");
  restoreDatabase(folder, "Vilco");
  sql("ALTER DATABASE [Vilco] SET MULTI_USER;");
  compose("stop", "minio");
  try {
    const clear = "import os,shutil; [shutil.rmtree(e.path) if e.is_dir(follow_symlinks=False) else os.remove(e.path) for e in list(os.scandir('/data'))]";
    withVolume(volume, "rw", clear, ["ignore", "ignore", "inherit"]);
    restoreObjects(folder, volume);
  } finally {
    compose("start", "minio");
  }
  console.log("Restored. Anything deleted after this backup is back, so delete it again.");
}

const [command, folder, confirmation] = process.argv.slice(2);
try {
  if (command === "create") {
    await create(resolve(folder ?? join(root, ".local", "backups", new Date().toISOString().replaceAll(/[:.]/g, "-"))));
  } else if (command === "verify" && folder) {
    await verify(resolve(folder));
  } else if (command === "restore" && folder && confirmation === "--yes") {
    await restore(resolve(folder));
  } else {
    throw new Error("Use: create [folder] | verify <folder> | restore <folder> --yes");
  }
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
