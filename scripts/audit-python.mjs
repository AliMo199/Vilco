// Looks up the locked Python packages at OSV.dev. npm and NuGet have such a check built in.
import { readFileSync } from "node:fs";

// Known problems that Vilco cannot run into. Remove an entry as soon as a fixed version exists.
const accepted = {
  "GHSA-rr9w-vmjp-9cg9": "needs a TIFF file and ImageMath. Vilco opens only PNG, JPEG and WebP, and never uses ImageMath.",
};

const lock = readFileSync(new URL("../services/uv.lock", import.meta.url), "utf8");
const packages = [...lock.matchAll(/\[\[package\]\]\r?\nname = "([^"]+)"\r?\nversion = "([^"]+)"/g)]
  .map(([, name, version]) => ({ name, version }))
  .filter(({ name }) => name !== "vilco-services");
const response = await fetch("https://api.osv.dev/v1/querybatch", {
  method: "POST",
  headers: { "Content-Type": "application/json" },
  body: JSON.stringify({
    queries: packages.map(({ name, version }) => ({ package: { name, ecosystem: "PyPI" }, version })),
  }),
});
if (!response.ok || packages.length === 0) {
  throw new Error(`The check did not run (${response.status}, ${packages.length} packages).`);
}
const { results } = await response.json();
const found = packages.flatMap(({ name, version }, index) =>
  (results[index].vulns ?? []).map(({ id }) => ({ id, text: `${name} ${version}: https://osv.dev/${id}` })));
for (const { id, text } of found.filter(({ id }) => id in accepted)) {
  console.log(`Accepted: ${text} ${accepted[id]}`);
}
const problems = found.filter(({ id }) => !(id in accepted)).map(({ text }) => text);
console.log(problems.length === 0 ? `No open problems in ${packages.length} Python packages.` : problems.join("\n"));
process.exitCode = problems.length === 0 ? 0 : 1;
