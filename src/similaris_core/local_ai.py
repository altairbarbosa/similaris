"""CPU inference for optional local vision models."""

import os
from pathlib import Path


def open_cpu_session(model_path: Path):
    from onnxruntime import InferenceSession, SessionOptions

    options = SessionOptions()
    options.intra_op_num_threads = min(4, os.cpu_count() or 1)
    options.add_session_config_entry("session.intra_op.allow_spinning", "0")
    return InferenceSession(str(model_path), sess_options=options, providers=["CPUExecutionProvider"])
