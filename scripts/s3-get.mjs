// Reads one object from S3-compatible storage. Enough for checking backups, without a library.
import { createHash, createHmac } from "node:crypto";

const hmac = (key, text) => createHmac("sha256", key).update(text).digest();
const hash = (data) => createHash("sha256").update(data).digest("hex");

/** Returns the content, or null when the object does not exist. */
export async function getObject({ url, bucket, accessKey, secretKey, region = "us-east-1" }, key) {
  const { host } = new URL(url);
  const path = `/${bucket}/${key.split("/").map(encodeURIComponent).join("/")}`;
  const time = new Date().toISOString().replaceAll(/[-:]|\.\d+/g, "");
  const scope = `${time.slice(0, 8)}/${region}/s3/aws4_request`;
  const names = "host;x-amz-content-sha256;x-amz-date";
  const request = ["GET", path, "", `host:${host}`, `x-amz-content-sha256:${hash("")}`, `x-amz-date:${time}`, "", names, hash("")];
  const signingKey = ["s3", "aws4_request"].reduce(
    hmac,
    hmac(hmac(`AWS4${secretKey}`, time.slice(0, 8)), region),
  );
  const signature = hmac(signingKey, ["AWS4-HMAC-SHA256", time, scope, hash(request.join("\n"))].join("\n")).toString("hex");
  const response = await fetch(url + path, {
    headers: {
      "x-amz-date": time,
      "x-amz-content-sha256": hash(""),
      Authorization: `AWS4-HMAC-SHA256 Credential=${accessKey}/${scope}, SignedHeaders=${names}, Signature=${signature}`,
    },
  });
  if (response.status === 404) {
    return null;
  }
  if (!response.ok) {
    throw new Error(`Storage answered ${response.status} for ${key}.`);
  }
  return Buffer.from(await response.arrayBuffer());
}
