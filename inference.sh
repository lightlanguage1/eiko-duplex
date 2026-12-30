#!/bin/bash
set -eu
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
build_dir="${EIKO_BUILD_DIR:-$PWD/build}"
if [[ ! -x "$build_dir/bin/llama-omni-server" && -z "${EIKO_BUILD_DIR:-}" ]]; then
    build_dir=/opt/build
fi
server="$build_dir/bin/llama-omni-server"
model_dir="${EIKO_MODEL_DIR:-$PWD/models/MiniCPM-o-5_5-gguf}"
if [[ ! -d "$model_dir" && -z "${EIKO_MODEL_DIR:-}" ]]; then
    model_dir="$PWD/../../models/MiniCPM-o-5_5-gguf"
fi
export CUDA_DEVICE_ORDER=PCI_BUS_ID CUDA_VISIBLE_DEVICES="${EIKO_GPU_ORDER:-0,1}"
export SML_TIMINGS=1 SML_TTS_GPU=0 SML_TOKEN2WAV_DEVICE=cuda:1
export Omni_BACKEND_DEVICE=CUDA0 MTMD_BACKEND_DEVICE=CUDA1
export OMNI_TTS_RETRY_FIRST=1 OMNI_O5_WINDOW_MODE=capacity OMNI_O5_EAGER_PCM=1
export OMNI_O5_AUDIO_GRACE_MS=120 OMNI_O5_REQUIRE_PROMPT_CACHE=1
export LD_LIBRARY_PATH="$build_dir/bin:/opt/cuda/lib:/usr/lib/wsl/lib:${LD_LIBRARY_PATH:-}"
export OMP_NUM_THREADS=4
context="${EIKO_CONTEXT:-262144}"
split="55,45"
if ! [[ "$context" =~ ^[1-9][0-9]{4,5}$ ]] || (( context < 16384 || context > 262144 || context % 1024 )); then
    echo "EIKO_CONTEXT must be a multiple of 1024 between 16384 and 262144" >&2
    exit 2
fi
ulimit -c 0
model="$model_dir/MiniCPM-o-5_5-Q4_K_M.gguf"
[[ -x "$server" ]] || { echo "Missing executable: $server" >&2; exit 1; }
[[ -r "$model" ]] || { echo "Missing weights: $model" >&2; exit 1; }
if [[ "${1:-}" == "--check" ]]; then
    printf 'Server: %s\nModel: %s\nDevices: %s\n' "$server" "$model" "$CUDA_VISIBLE_DEVICES"
    printf 'Context: %s  Split: %s  Estimated FP16 KV: %s MiB\n' "$context" "$split" "$((context * 20 / 1024))"
    exit 0
fi
printf 'EIKO_CONTEXT=%s\n' "$context" >engine.log
exec "$server" -m "$model" --no-mmap -ngl 99 --split-mode layer --tensor-split "$split" -t 6 -b 1024 -ub 256 -c "$context" --host 127.0.0.1 --port 19095 --seed 123 >>engine.log 2>&1
