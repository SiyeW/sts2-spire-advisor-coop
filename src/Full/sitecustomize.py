import sys
from pathlib import Path
entry = Path(sys.argv[0]).resolve()
if entry.name == "advisor_server.py" and entry.parent.parent.name == "SpireAdvisor":
    import hashlib
    server = entry.parent
    coop = server.parent.parent / "SpireAdvisorCoop"
    if (coop / "coop_gpu.py").is_file() and hashlib.sha256((server/"infer.py").read_bytes()).hexdigest() == "01773991ddb1e380c42859cd3072a5df5e9782d0e409aec29d40508713c499c8":
        sys.path[:0] = [str(server), str(coop)]
        import coop_gpu
        coop_gpu.install()
    else:
        import os
        os.environ["CUDA_VISIBLE_DEVICES"] = ""
