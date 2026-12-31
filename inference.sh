#!/bin/bash
set -eu
cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
source "$PWD/engine-paths.sh"
source "$PWD/engine-plan.sh"
resolve_engine_paths "$PWD"
build_dir="${EIKO_BUILD_DIR:-$PWD/build}"
server="$build_dir/bin/llama-omni-server"
model_dir="${EIKO_MODEL_DIR:-$PWD/models/MiniCPM-o-5_5-gguf}"
model="$model_dir/MiniCPM-o-5_5-Q4_K_M.gguf"
[[ -x "$server" ]] || fail_plan "Missing executable: $server"
[[ -r "$model" ]] || fail_plan "Missing weights: $model"
if [[ "${1:-}" == --server-path ]]; then readlink -f -- "$server"; exit; fi
plan_runtime
export SML_TIMINGS=1 OMNI_TTS_RETRY_FIRST=1 OMNI_O5_WINDOW_MODE=capacity OMNI_O5_EAGER_PCM=1
export OMNI_O5_AUDIO_GRACE_MS=120 OMNI_O5_REQUIRE_PROMPT_CACHE=1
export LD_LIBRARY_PATH="$build_dir/bin:${LD_LIBRARY_PATH:-}"
export OMP_NUM_THREADS=4
ulimit -c 0

describe_plan() {
    printf 'Server: %s\nModel: %s\nDevices: %s\n' "$server" "$model" "$CUDA_VISIBLE_DEVICES"
    printf 'Mode: %s  GPU layers: %s  Split: %s  Context: %s  KV estimate: %s MiB\n' "$mode" "$layers" "$split" "$context" "$((context*20/1024))"
    printf 'Available RAM: %s MiB  Resident target: ~%s MiB  Mapping: %s\n' "$ram_free" "$ram_need" "${mapping[0]:-mmap}"
    printf 'Host free: %s MiB  Host minimum: %s MiB  Guest minimum: %s MiB\n' "$host_free" "$host_min" "$guest_min"
}
if [[ "${1:-}" == --check ]]; then describe_plan; check_memory; exit; fi
check_memory
printf 'EIKO_CONTEXT=%s\n' "$context" >engine.log
describe_plan >>engine.log
exec "$server" -m "$model" "${mapping[@]}" -ngl "$layers" "${device_args[@]}" -t 6 -b 512 -ub 256 -c "$context" --host 127.0.0.1 --port 19095 --seed 123 >>engine.log 2>&1
