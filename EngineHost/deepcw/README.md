# DeepCW model (Nexus's AI CW decoder)

`model.onnx` and `model.onnx.json` are the DeepCW model from https://github.com/e04/deepcw-engine
(**AGPL-3.0-only, (c) e04**), as Nexus ships it: constant-folded at the decoder's fixed 15 s window
(see Nexus's `src-tauri/resources/deepcw/README.md` for the exact command). They are not kept in
this repo; `scripts\fetch-deepcw.ps1` downloads them from Nexus's `deepcw-model-v1` release and
checks their SHA-256.

The full license text, `LICENSE.AGPL-3.0.txt`, ships next to the model. The model's corresponding
source is the upstream repository above; the only change is Nexus's constant-folding. The code
that calls the model is Nexus's (GPL-3.0-only), built into jimmy-engine-host.exe.
