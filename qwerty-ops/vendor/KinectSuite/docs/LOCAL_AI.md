# Running the AI fully locally: models, Whisper, Piper

Everything in the agent works with **tiny models on your own hardware** - no account, no cloud, no data
leaving the PC. This page is the setup guide. The fast path is `scripts/setup-local-ai.ps1`; the same
downloads are available with progress bars in the app (**AI Agent → Models**).

## 1. Ollama and the small models

1. Install [Ollama](https://ollama.com/download) (`winget install Ollama.Ollama`).
2. Pick a profile - *Lean / Balanced / Strong* in **AI Agent → Models**, or
   `scripts\setup-local-ai.ps1 -Profile Lean|Balanced|Strong`:

| Profile | RAM | Fast (router) | Brain | Vision | Coder | Embeddings |
|---|---|---|---|---|---|---|
| **Lean** | 4-8 GB, no GPU | `qwen3:0.6b` | `qwen3:1.7b` | `moondream` | `qwen2.5-coder:1.5b` | `all-minilm` (50 MB) |
| **Balanced** | 8-16 GB | `qwen3.5:0.8b` | `qwen3.5:4b` | `qwen3.5:4b` (same model - one load) | `qwen2.5-coder:3b` | `nomic-embed-text` |
| **Strong** | 16+ GB / GPU | `qwen3.5:2b` | `qwen3.5:9b` | `qwen3.5:9b` | `qwen2.5-coder:7b` | `embeddinggemma` |

The catalog in the app lists ~40 lightweight models (SmolLM2 135M/360M/1.7B, Gemma 3 270M/1B/4B,
Gemma 4 E2B/E4B, Qwen3 0.6B-8B, Qwen3.5 0.8B-9B, Llama 3.2 1B/3B, Phi-4-mini, Ministral 3 3B, Granite 3.3 2B,
Hermes 3 3B/8B, DeepSeek-R1 1.5B, Moondream, Qwen2.5-VL 3B, LLaVA-Phi3, MiniCPM-V, Qwen2.5-Coder 1.5B/3B/7B,
and five embedding models) with *what it can do*, *approximate size* and a **fit** estimate for your RAM
(comfortable / tight / too big). Sizes are the default 4-bit builds and drift between releases; installed
models show their real size. Tags that your Ollama version doesn't know yet simply fail to download with
Ollama's own message.

**Why several small models instead of one big one?** A 0.6B router answers in a blink and stays loaded; the
4B brain only wakes for real work; vision and embeddings use their own tiny models. Each agent also sees only
5-12 tools, which is what makes 1-4B models reliable at tool calling.

### Ollama settings that matter on small machines

Set once (the script does it): `OLLAMA_CONTEXT_LENGTH=8192` (the agent's prompt, tools and memory need more
than the old 4096 default), `OLLAMA_KEEP_ALIVE=10m`, `OLLAMA_MAX_LOADED_MODELS=2`, `OLLAMA_FLASH_ATTENTION=1`,
`OLLAMA_KV_CACHE_TYPE=q8_0`. Restart Ollama afterwards. The Models tab also has *Keep the Fast model loaded*
and *Unload everything from RAM*.

### Tool calling and reasoning models

* Models with native function calling (`qwen3*`, `llama3.2`, `phi4-mini`, `hermes3`, ...) use it. Models
  without (`gemma3`, `smollm2`, `deepseek-r1`) automatically use a plain JSON protocol; the app also learns this
  the first time a server answers "does not support tools". Force a mode in **Safety → Tool calling**.
* Reasoning models (Qwen3 / Qwen3.5 / DeepSeek-R1) are run with thinking **off** by default - it is several
  times faster and tool calls don't need it. Turn it on in **Safety** if you want slow, careful answers.

## 2. Whisper: the ears (optional)

The hands-free assistant needs a speech-to-text server. Any server that accepts a multipart WAV upload works;
the tested shape is [whisper.cpp](https://github.com/ggml-org/whisper.cpp)'s `whisper-server`:

```
whisper-server.exe -m ggml-base.en.bin --host 127.0.0.1 --port 8080
```

Then set **AI Agent → Models → Whisper URL** to `http://127.0.0.1:8080/inference`
(OpenAI-compatible servers such as faster-whisper-server use `.../v1/audio/transcriptions`).
Model size trade-off: `tiny.en` (75 MB, fastest), `base.en` (142 MB, a good default), `small.en` (466 MB, best
for noisy rooms). Download from `huggingface.co/ggerganov/whisper.cpp`.

How it listens: the microphone (the Kinect's 4-mic array, or the default recording device if no Kinect is
plugged in) is cut into sentences by a voice-activity detector with an adaptive noise floor; each sentence goes
to Whisper; a transcript that starts with the wake word (default **"kinect"**, matched fuzzily so "connect"
and "kinnect" work) is a command. A bare "hey kinect" makes it answer "Yes?" and take the next sentence as the
command. The ear mutes itself while the PC is talking, so it never answers itself. The Kinect audio stream can
only be opened once, so turning this on pauses the SAPI phrase engine on the Voice Control page (and vice versa).

## 3. Piper: the voice (optional)

[Piper](https://github.com/rhasspy/piper) is a fast, natural-sounding offline neural voice. Set
**piper.exe** and **Piper voice (.onnx)** on the Models tab (e.g. `en_US-lessac-medium` from
`huggingface.co/rhasspy/piper-voices`). If unset, replies are spoken with the Windows voice as before.

## 4. Check it works

```
curl http://127.0.0.1:11434/api/version          # Ollama is up
ollama list                                        # models installed
ollama ps                                          # what is in RAM right now
```

Then **AI Agent → Chat**: tick *Enable the AI agent* and try "what time is it" (answered with no model at all),
"remember that I like green tea", and - with the Kinect running and a Vision model set - "what do you see?".

## 5. Troubleshooting

| Symptom | Fix |
|---|---|
| "Ollama doesn't seem to be running" | Start the Ollama app or `ollama serve`. |
| First answer takes a minute | The model is loading from disk. Use *Keep the Fast model loaded*; pick a smaller Brain. |
| Replies are cut off / the agent forgets its tools | Raise `OLLAMA_CONTEXT_LENGTH` (8192 or 16384). |
| Tool calls come out as text or garbage | Try Brain `qwen3:4b`/`llama3.2:3b`, or set Tool calling to *Json*. |
| "no vision model is configured" | Assign a model with *vision* (moondream, qwen3.5, gemma3:4b) to the Vision role. |
| Hands-free hears nothing | Is whisper-server running? **Test Whisper**. Close the Voice Control page's listener. |
| It answers "thank you" to silence | A known Whisper habit on quiet audio; the client filters it. Raise the VAD threshold if it persists. |
