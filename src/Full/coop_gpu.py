import logging, time, threading
from pathlib import Path
import torch, infer
from spire.tokenize import BatchShape

log = logging.getLogger("coop.gpu")
gate = threading.RLock()
standard = BatchShape(1, 224, 32, 512, 512, 1024, 1024)

class Padded:
    def __init__(self, tok):
        self.base = tok

    def __getattr__(self, name):
        return getattr(self.base, name)

    def collate(self, samples, **kwargs):
        if len(samples) == 1 and not kwargs and getattr(self, "warming", False):
            return self.base.collate(samples, shape=standard)
        return self.base.collate(samples, **kwargs)

    def collate_encoded(self, enc, lo=0, hi=None, *, shape=None):
        if shape is None and standard.fits(self.base.shape_encoded(enc, lo, len(enc) if hi is None else hi)):
            shape = standard
        return self.base.collate_encoded(enc, lo, hi, shape=shape)

class Replay:
    def __init__(self, m):
        self.forward = m.net.forward
        self.box = m.raw_score_box
        self.graph = None

    def __call__(self, batch, *args, **kwargs):
        if args or kwargs or not torch.is_inference_mode_enabled():
            return self.forward(batch, *args, **kwargs)
        key = [(k, v.shape, v.dtype, v.device) if torch.is_tensor(v) else (k,v) for k,v in batch.items()]
        if self.graph is None:
            start = time.perf_counter()
            stream = torch.cuda.Stream()
            stream.wait_stream(torch.cuda.current_stream())
            with torch.cuda.stream(stream):
                for _ in range(3):
                    self.forward(batch)
            torch.cuda.current_stream().wait_stream(stream)
            graph = torch.cuda.CUDAGraph()
            with torch.cuda.graph(graph, stream=stream):
                self.out = self.forward(batch)
                self.raw = self.box[0]
            self.graph, self.src, self.key = graph, batch, key
            log.warning("FP32 graph ready %.2fs, allocated %.0f MiB", time.perf_counter()-start, torch.cuda.memory_allocated()/2**20)
        elif key != self.key:
            if not getattr(self,"reported",False):
                log.warning("oversized or different input, direct forward: %s", key)
                self.reported = True
            return self.forward(batch)
        else:
            for k,v in batch.items():
                if torch.is_tensor(v):
                    self.src[k].copy_(v)
        self.graph.replay()
        self.box[0] = self.raw
        return self.out

def install():
    torch.set_num_threads(2)
    torch.backends.cuda.matmul.allow_tf32 = False
    infer._bf16_autocast_enabled = lambda device: False
    warm = infer.warmup_model
    def prepare(m):
        if m.device.type == "cuda":
            if torch.cuda.mem_get_info()[0] < 650*2**20:
                raise RuntimeError("low VRAM, using CPU")
            m.tok = Padded(m.tok)
            m.net.forward = Replay(m)
            m.tok.warming = True
            try:
                warm(m)
            finally:
                m.tok.warming = False
        else:
            warm(m)
    infer.warmup_model = prepare

    original = infer.AdvisorEngine.handle_request
    peers = {}
    session = None
    def dispatch(engine, header, frame_bytes):
        nonlocal session
        with gate:
            if header.get("op") == "coop_probe":
                return {"ok": True, "coop": 1}
            if header.get("op") != "coop_view":
                return original(engine, header, frame_bytes)
            if session != header["session"]:
                peers.clear()
                session = header["session"]
            role, mode = header["role"], header["mode"]
            catalog = engine.dread_char_ckpts if "dread" in mode.lower() else engine.char_ckpts
            path = Path(catalog[role])
            if path not in peers:
                if len(peers) >= 4:
                    raise RuntimeError("too many watched models")
                if engine.model.ckpt_path.resolve() == path.resolve():
                    peers[path] = infer.AdvisorEngine.from_loaded_model(engine.model)
                else:
                    peers[path] = infer.AdvisorEngine(path, device="auto", vocab_dir=engine.vocab_dir)
                log.info("watch session ready: %s", role)
            peer = peers[path]
            if not frame_bytes:
                return {"flags": int(peer.model.reset_flags)}
            return peer.infer(req_id=header["step"],game=header["seat"],game_mode=mode,
                frame_bytes=frame_bytes,prev_action=header["prev"],
                prev_step_id=header["step"]-1,reset_flags=header["flags"])
    infer.AdvisorEngine.handle_request = dispatch
