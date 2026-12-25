# 0004: Local object storage

Status: accepted, review before M7

MinIO archived its community edition and withdrew its public images during 2026. The specification still asks for MinIO
locally, so `compose.yaml` uses Chainguard's free MinIO build, pinned by digest.

This is for local development and CI only. Do not deploy it: the upstream project no longer receives fixes. The API uses
only the S3 protocol, so production can use any S3-compatible service. If the image disappears, SeaweedFS and RustFS are
maintained Apache 2.0 candidates. Neither has been tested with Vilco.
