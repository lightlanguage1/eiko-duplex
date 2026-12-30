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
ulimit -c 0
model="$model_dir/MiniCPM-o-5_5-Q4_K_M.gguf"
[[ -x "$server" ]] || { echo "Missing executable: $server" >&2; exit 1; }
[[ -r "$model" ]] || { echo "Missing weights: $model" >&2; exit 1; }
if [[ "${1:-}" == "--check" ]]; then
    printf 'Server: %s\nModel: %s\nDevices: %s\n' "$server" "$model" "$CUDA_VISIBLE_DEVICES"
    exit 0
fi
exec "$server" -m "$model" --no-mmap -ngl 99 --split-mode layer --tensor-split 6,4 -t 6 -b 1024 -ub 256 -c 16384 --host 127.0.0.1 --port 19095 --seed 123 >engine.log 2>&1
