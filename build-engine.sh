#!/usr/bin/env bash
# Rebuild only the duplex target. Preparation O(source bytes), verification O(source bytes).
set -euo pipefail
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
source "$root/engine-paths.sh"
resolve_engine_paths "$root"
src="$root/engine"
build="${EIKO_BUILD_DIR:-$root/build}"
revision="$(tr -d '[:space:]' < "$root/engine.commit")"
upstream=https://github.com/tc-mb/llama.cpp-omni
patch_file="$root/patches/dual-gpu.patch"
[[ "$revision" =~ ^[0-9a-f]{40}$ ]] || { echo 'Invalid engine.commit' >&2; exit 2; }

check_hashes() {
    (cd "$src" && sha256sum --check --status "$root/patches/$1.sha256")
}

fetch_source() {
    [[ ! -e "$src" ]] || { echo 'Existing engine directory left untouched' >&2; exit 2; }
    mkdir "$src"
    curl -fsSL --retry 2 "$upstream/archive/$revision.tar.gz" |
        tar -xz --strip-components=1 -C "$src"
}

prepare_source() {
    [[ -f "$src/CMakeLists.txt" ]] || { echo 'Missing engine. Run bash build-engine.sh --fetch first.' >&2; exit 2; }
    if check_hashes patched; then return; fi
    check_hashes upstream || { echo 'Unexpected sources. Refusing to modify engine.' >&2; exit 2; }
    patch --dry-run --batch --forward --fuzz=0 -d "$src" -p1 < "$patch_file"
    patch --batch --forward --fuzz=0 -d "$src" -p1 < "$patch_file"
    check_hashes patched
}

check_audio() {
    (cd "$src" && printf '%s  tools/omni/audition.cpp\n' "$1" | sha256sum --check --status -)
}

prepare_audio() {
    local audio_patch="$root/patches/audio-cpu.patch"
    if check_audio "33d387701c62a8978bbee750925e77f27f045e7c19109bc503dddbfcacccb61d"; then return; fi
    check_audio "c494dc7c14a05a1d49f5a402394ef2e7f86d9df22b00cd40656584b206ff8617" || { echo 'Unexpected audio sources' >&2; exit 2; }
    patch --dry-run --batch --forward --fuzz=0 -d "$src" -p1 < "$audio_patch"
    patch --batch --forward --fuzz=0 -d "$src" -p1 < "$audio_patch"
    check_audio "33d387701c62a8978bbee750925e77f27f045e7c19109bc503dddbfcacccb61d"
}

compile_server() {
    local cuda=ON
    if [[ "${EIKO_CPU_ONLY:-0}" == 1 ]]; then cuda=OFF; fi
    cmake -S "$src" -B "$build" -G Ninja \
        -DCMAKE_BUILD_TYPE=Release -DCMAKE_CUDA_ARCHITECTURES='75-real;86-real' \
        -DCMAKE_CUDA_FLAGS_RELEASE='-O2 -DNDEBUG' \
        -DGGML_CUDA="$cuda" -DGGML_NATIVE=ON -DGGML_CUDA_NO_PEER_COPY=ON \
        -DGGML_CUDA_NCCL=OFF -DGGML_CCACHE=OFF -DLLAMA_OPENSSL=OFF \
        -DLLAMA_BUILD_APP=OFF -DLLAMA_BUILD_TESTS=OFF -DLLAMA_BUILD_EXAMPLES=OFF \
        -DLLAMA_BUILD_UI=OFF -DLLAMA_BUILD_SERVER=ON -DLLAMA_BUILD_TOOLS=ON
    cmake --build "$build" --target llama-omni-server --parallel "${EIKO_BUILD_JOBS:-4}"
    test -x "$build/bin/llama-omni-server"
}

case "${1:-}" in
    --check) check_hashes patched; check_audio "33d387701c62a8978bbee750925e77f27f045e7c19109bc503dddbfcacccb61d"; echo 'Patched engine hashes OK'; exit 0 ;;
    --fetch) fetch_source; prepare_source; prepare_audio; exit 0 ;;
    '') prepare_source; prepare_audio; compile_server ;;
    *) echo 'Usage: bash build-engine.sh [--fetch|--check]' >&2; exit 2 ;;
esac
