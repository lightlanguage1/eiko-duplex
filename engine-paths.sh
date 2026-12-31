# Read optional per-machine paths as plain text, never as shell commands.
resolve_engine_paths() {
    local root="$1" key value compiler folder
    if [[ -f "$root/.eiko.wsl.local" ]]; then
        while IFS='=' read -r key value || [[ -n "$key" ]]; do
            case "$key" in
                EIKO_BUILD_DIR|EIKO_MODEL_DIR|CUDA_HOME)
                    if [[ -z "${!key:-}" && -n "$value" ]]; then
                        export "$key=$value"
                    fi ;;
            esac
        done < <(tr -d '\r' < "$root/.eiko.wsl.local")
    fi
    if [[ -z "${CUDA_HOME:-}" ]] && compiler="$(command -v nvcc)"; then
        CUDA_HOME="$(dirname "$(dirname "$(readlink -f "$compiler")")")"
    fi
    if [[ -n "${CUDA_HOME:-}" ]]; then
        export PATH="$CUDA_HOME/bin:$PATH"
        for folder in "$CUDA_HOME/lib" "$CUDA_HOME/lib64"; do
            if [[ -d "$folder" ]]; then export LD_LIBRARY_PATH="$folder:${LD_LIBRARY_PATH:-}"; fi
        done
    fi
    if [[ -d /usr/lib/wsl/lib ]]; then export LD_LIBRARY_PATH="/usr/lib/wsl/lib:${LD_LIBRARY_PATH:-}"; fi
}
