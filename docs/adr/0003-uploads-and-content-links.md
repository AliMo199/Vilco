# 0003: Uploads and content links

Status: accepted

- The API identifies PNG, JPEG and WebP from their bytes and ignores the claimed type and extension. SVG is rejected.
- The API reads image dimensions, but never decodes pixels. The design processor does that in its own process.
- Files become usable only after a background job confirms the stored bytes match the accepted hash and re-encodes the
  image. Only the re-encoded copies, without metadata, are ever shown or analyzed.
- Previews use links encrypted by the API that expire after five minutes. S3 presigned URLs were not used because they
  disclose bucket names and object keys. Anyone holding a link can open the file until it expires.
- There is no malware scanner yet.
