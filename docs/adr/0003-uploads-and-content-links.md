# 0003: Uploads and content links

Status: accepted

- The API identifies PNG, JPEG and WebP from their bytes and ignores the claimed type and extension. SVG is rejected.
- The API reads image dimensions, but never decodes pixels. Decoding untrusted images belongs in the isolated design
  processor (M2), which must also re-encode them before use.
- Files become usable only after a background job confirms that the stored bytes match the accepted hash.
- Previews use links encrypted by the API that expire after five minutes. S3 presigned URLs were not used because they
  disclose bucket names and object keys. Anyone holding a link can open the file until it expires.
- There is no malware scanner yet.
