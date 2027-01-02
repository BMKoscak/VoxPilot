# Training the wake phrase detector

`src/wake.js` recognises "Hey Pilot", "Zbudi se" and "Wake up" with Google's speech embedding network and a small classifier. These scripts train the classifier, on synthetic speech only: about 1,000 English voices, and Slavic and other European voices for accents.

```bash
pip install numpy scipy onnxruntime
apt install espeak-ng hunspell-sl wamerican
export PIPER_VOICES=voices WAKE_TRAINING=training

python generate.py 0 1      # speech: the phrases, look-alikes and ordinary talk (a few hours on a laptop)
python features.py 0        # add rooms, noise and microphones
python train.py             # writes src/wake/phrases.json
node ../eval-voice.js       # measure
```

To add a phrase, describe its sounds in `generate.py` (`wake`), add sound-alikes, and extend `phrases` and the thresholds in `train.py`. The voices under `HELD`, and the only Slovenian voice, are never used for training, so the evaluation stays honest.
