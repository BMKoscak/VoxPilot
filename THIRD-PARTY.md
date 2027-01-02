# Third-party software and models

VoxPilot itself is MIT licensed. It contains or downloads the following.

## In the installer

| Component | Licence |
|:--|:--|
| [Whisper Base](https://github.com/openai/whisper) by OpenAI, as [Xenova/whisper-base](https://huggingface.co/Xenova/whisper-base) | MIT (model), Apache 2.0 (conversion) |
| [speech_embedding](https://tfhub.dev/google/speech_embedding/1) by Google (`src/wake/embedding_model.onnx`, `melspectrogram.onnx`), in the ONNX form published by [openWakeWord](https://github.com/dscripka/openWakeWord) | Apache 2.0 |
| [Transformers.js](https://github.com/huggingface/transformers.js), [kokoro-js](https://github.com/hexgrad/kokoro), [phonemizer.js](https://github.com/xenova/phonemizer.js), [sharp](https://github.com/lovell/sharp) | Apache 2.0 |
| [eSpeak NG](https://github.com/espeak-ng/espeak-ng), inside phonemizer.js, used by the offline English voice | GPL 3.0 or later |
| [libvips](https://github.com/libvips/libvips), inside sharp | LGPL 3.0 or later |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime), [msedge-tts](https://github.com/Migushthe2nd/MsEdge-TTS) | MIT |
| [Node.js](https://github.com/nodejs/node/blob/main/LICENSE) | MIT and others |
| [.NET and WPF](https://github.com/dotnet/wpf) | MIT |

The licence of every npm package is in its folder under `node_modules`.

The wake phrase classifier (`src/wake/phrases.json`) was trained for VoxPilot on synthetic speech, as described in `scripts/wake-training`. openWakeWord's own pre-trained wake word models are not used.

## Downloaded only when you choose them

| Model | Licence |
|:--|:--|
| [Whisper Tiny and Small](https://github.com/openai/whisper) | MIT (model), Apache 2.0 (conversion) |
| [Parakeet TDT 0.6B v3](https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3) by NVIDIA, as [istupakov/parakeet-tdt-0.6b-v3-onnx](https://huggingface.co/istupakov/parakeet-tdt-0.6b-v3-onnx) | CC BY 4.0 |
| [Kokoro 82M](https://huggingface.co/hexgrad/Kokoro-82M) | Apache 2.0 |
