import base64, json, os, sys
from pathlib import Path
pipe = sys.stdout
sys.stdout = sys.stderr
mod, models = map(Path, sys.argv[1:3])
sys.path.insert(0, str(mod / "server"))
from protocol import AdvisorClient
import uuid
session = uuid.uuid4().hex
client = None
catalogs = None
engines = {}
if len(sys.argv) > 3 and int(sys.argv[3]) > 0:
    try:
        probe = AdvisorClient(port=int(sys.argv[3]), timeout=60).connect()
        if probe.call({"op":"coop_probe"}).get("coop") == 1:
            client = probe
        else:
            probe.close()
    except OSError:
        pass

def handle(q):
    global catalogs
    role = q["role"]
    if client:
        header = {k:v for k,v in q.items() if k!="data"}
        reply = client.call(dict(header, op="coop_view",session=session),base64.b64decode(q.get("data","")))
        if "flags" in reply:
            return reply
        path = reply.get("model_file") or role
    else:
        import torch, infer
        if catalogs is None:
            torch.set_num_threads(2)
            catalogs = infer.discover_character_ckpts_by_mode(models, extra_models_dirs=[mod / "models", mod.parent / "models"])
        path = catalogs["dread" in q["mode"].lower()][role]
        if path not in engines:
            engines[path] = infer.AdvisorEngine(path, device="cpu", vocab_dir=mod / "vocab")
        engine = engines[path]
        if "data" not in q:
            return {"flags":int(engine.model.reset_flags)}
        reply = engine.infer(req_id=q["step"], game=q["seat"], game_mode=q["mode"],
            frame_bytes=base64.b64decode(q["data"]), prev_action=q["prev"],
            prev_step_id=q["step"]-1, reset_flags=q["flags"])
    if reply.get("character_mismatch") or reply.get("model_character") != role or reply.get("frame_character") != role:
        raise ValueError("watched character mismatch")
    if "actions" not in reply:
        raise ValueError(str(reply.get("error")))
    return {"role":role, "actions":reply["actions"], "step":q["step"], "model":Path(path).stem,
            **{k:reply.get(k) for k in ("pwin","value","hp_pred","floors_pred","infer_ms","entropy")}}

for line in sys.stdin:
    try:
        result = handle(json.loads(line))
        answer = json.dumps(result, allow_nan=False)
    except Exception as e:
        answer = json.dumps({"error":str(e)[:300]})
    print(answer, file=pipe, flush=True)
