"""Stateless Vilco services. The platform API owns all state."""

import os

# ONNX Runtime, which runs the text reader, reports usage to Microsoft unless this is set before it loads.
os.environ["ORT_DISABLE_TELEMETRY"] = "1"
