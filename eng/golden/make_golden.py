"""Generate golden reference data for the C# tokenizer/encoder parity tests.

Run once (dev only) after downloading the models:
    python eng/golden/make_golden.py <models-dir>
Writes synthetic images + JSON fixtures to tests/LocalSearch.Tests/Golden/.
Only synthetic inputs are used: no personal data.
"""
import json
import math
import os
import sys

import numpy as np
import onnxruntime as ort
from PIL import Image, ImageDraw, ImageFont
from tokenizers import Tokenizer

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
OUT = os.path.join(ROOT, "tests", "LocalSearch.Tests", "Golden")
MODELS = sys.argv[1]
SIG = os.path.join(MODELS, "siglip2-base-p16-224")
E5 = os.path.join(MODELS, "multilingual-e5-small")
LOGIT_SCALE = 4.7244534
LOGIT_BIAS = -16.771725

os.makedirs(os.path.join(OUT, "images"), exist_ok=True)

# ---------------- synthetic images ----------------
def canvas(color=(255, 255, 255)):
    return Image.new("RGB", (320, 240), color)

images = {}
im = canvas(); d = ImageDraw.Draw(im); d.ellipse((100, 60, 220, 180), fill=(220, 30, 30)); images["red_circle"] = im
im = canvas(); d = ImageDraw.Draw(im); d.rectangle((100, 60, 220, 180), fill=(30, 60, 220)); images["blue_square"] = im
im = canvas(); d = ImageDraw.Draw(im); d.polygon([(160, 40), (260, 200), (60, 200)], fill=(30, 170, 60)); images["green_triangle"] = im
im = canvas((20, 20, 60)); d = ImageDraw.Draw(im)
for i in range(60):
    x = (i * 53) % 320; y = (i * 97) % 240; d.ellipse((x, y, x + 3, y + 3), fill=(255, 255, 230))
images["night_sky_stars"] = im
im = canvas(); d = ImageDraw.Draw(im)
try:
    font = ImageFont.truetype("arial.ttf", 44)
except OSError:
    font = ImageFont.load_default()
d.text((40, 90), "INVOICE #42", fill=(0, 0, 0), font=font); images["text_invoice"] = im
# Tall image to exercise non-square resize.
im = Image.new("RGB", (200, 400), (255, 200, 0)); images["yellow_tall"] = im

for name, img in images.items():
    img.save(os.path.join(OUT, "images", f"{name}.png"))

# ---------------- SigLIP2 ----------------
sig_tok = Tokenizer.from_file(os.path.join(SIG, "tokenizer.json"))

def siglip_ids(text):
    # Model was trained on lower-cased text, padded to exactly 64 tokens (pad id 0), EOS appended by tokenizer.
    enc = sig_tok.encode(text.lower())
    ids = enc.ids[:64]
    return ids + [0] * (64 - len(ids))

def preprocess(img):
    img = img.convert("RGB").resize((224, 224), Image.Resampling.BILINEAR)
    a = np.asarray(img, dtype=np.float32) / 255.0
    a = (a - 0.5) / 0.5
    return a.transpose(2, 0, 1)[None, ...]

def l2(v):
    v = np.asarray(v, dtype=np.float32)
    return v / np.linalg.norm(v)

vision = ort.InferenceSession(os.path.join(SIG, "vision_model.onnx"), providers=["CPUExecutionProvider"])
text_fp32 = ort.InferenceSession(os.path.join(SIG, "text_model.onnx"), providers=["CPUExecutionProvider"])
text_int8 = ort.InferenceSession(os.path.join(SIG, "text_model_int8.onnx"), providers=["CPUExecutionProvider"])

prompts = [
    "a red circle",
    "a blue square",
    "a green triangle",
    "stars in the night sky",
    "an invoice document",
    "a yellow rectangle",
    "two adults holding a baby sitting on a sofa",
    "一个红色的圆",
    "夜空中的星星",
    "Café crème — naïve résumé 😀",
    "   leading and trailing spaces   ",
    "",
]

sig_cases = []
for p in prompts:
    ids = siglip_ids(p)
    arr = np.array([ids], dtype=np.int64)
    e32 = l2(text_fp32.run(["pooler_output"], {"input_ids": arr})[0][0])
    e8 = l2(text_int8.run(["pooler_output"], {"input_ids": arr})[0][0])
    sig_cases.append({"text": p, "ids": ids, "emb_fp32": e32.round(6).tolist(), "emb_int8": e8.round(6).tolist()})

img_cases = []
for name, img in images.items():
    pv = preprocess(img)
    e = l2(vision.run(["pooler_output"], {"pixel_values": pv})[0][0])
    img_cases.append({"name": name, "file": f"images/{name}.png", "emb": e.round(6).tolist()})

# Probability matrix (prompt x image) for semantic sanity.
probs = []
for c in sig_cases:
    row = []
    for ic in img_cases:
        cos = float(np.dot(c["emb_fp32"], ic["emb"]))
        row.append(round(1 / (1 + math.exp(-(math.exp(LOGIT_SCALE) * cos + LOGIT_BIAS))), 6))
    probs.append(row)

json.dump({
    "model": "onnx-community/siglip2-base-patch16-224-ONNX",
    "logit_scale": LOGIT_SCALE, "logit_bias": LOGIT_BIAS,
    "text": sig_cases, "images": img_cases, "probs": probs,
}, open(os.path.join(OUT, "siglip2.json"), "w", encoding="utf-8"), ensure_ascii=False)

# ---------------- multilingual-e5-small ----------------
e5_tok = Tokenizer.from_file(os.path.join(E5, "tokenizer.json"))
e5 = ort.InferenceSession(os.path.join(E5, "model_int8.onnx"), providers=["CPUExecutionProvider"])
e5_texts = [
    "query: calcium imaging of neurons",
    "passage: Two-photon calcium imaging was used to record neuronal activity in mouse cortex.",
    "passage: The quarterly invoice is due on the first of the month.",
    "query: 发票",
    "passage: 这是一份关于神经元钙成像的研究报告。",
    "query: Café crème — naïve résumé 😀",
]
e5_cases = []
for t in e5_texts:
    enc = e5_tok.encode(t)
    ids = enc.ids[:512]
    mask = [1] * len(ids)
    out = e5.run(["last_hidden_state"], {
        "input_ids": np.array([ids], dtype=np.int64),
        "attention_mask": np.array([mask], dtype=np.int64),
        "token_type_ids": np.zeros((1, len(ids)), dtype=np.int64),
    })[0][0]
    emb = l2(out.mean(axis=0))
    e5_cases.append({"text": t, "ids": ids, "emb": emb.round(6).tolist()})
json.dump({"model": "Xenova/multilingual-e5-small (model_int8.onnx)", "cases": e5_cases},
          open(os.path.join(OUT, "e5.json"), "w", encoding="utf-8"), ensure_ascii=False)

print("prompt x image probabilities:")
names = [c["name"] for c in img_cases]
print("".ljust(46) + " ".join(n[:10].rjust(10) for n in names))
for c, row in zip(sig_cases, probs):
    print(c["text"][:45].ljust(46) + " ".join(f"{p:10.4f}" for p in row))
print("fp32 vs int8 text cos:", [round(float(np.dot(c["emb_fp32"], c["emb_int8"])), 4) for c in sig_cases])
