# V3 Emotion & Response Adaptation Evaluation

Run from `voice-agent/`:

```bash
.venv/bin/python -m evaluation.emotion.report
```

## Limitations
- Datasets in `datasets/` are synthetic, manually authored English, Hindi, and Hinglish test cases.
- They measure software behavior (negation, past-tense, corrections, conflict handling, abstention, and response-adapter safety), **not** clinical accuracy or real-world child emotion recognition.
- No real children's voice recordings are stored or used.
