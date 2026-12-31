# MiniCPM-o 5.5 Q4_K_M only. All budgets in MiB; these are estimates, not allocator guarantees.
# EIKO_DEVICE=auto|cpu|single|dual|hybrid. Explicit EIKO_GPU_ORDER uses PCI order.
fail_plan() { printf 'EIKO: %s\n' "$*" >&2; return 2; }

read_devices() {
    local inventory line address free
    inventory=$(nvidia-smi --query-gpu=pci.bus_id,memory.free --format=csv,noheader,nounits 2>/dev/null || true)
    devices=()
    while IFS=, read -r address free; do
        free=${free//[[:space:]]/}
        [[ "$free" =~ ^[0-9]+$ ]] && devices+=("$free")
    done < <(printf '%s\n' "$inventory" | LC_ALL=C sort)
    return 0
}

choose_devices() {
    local index first=-1 second=-1 order=${EIKO_GPU_ORDER:-}
    primary=0 secondary=0
    [[ "$mode" != cpu ]] || return 0
    if [[ -n "$order" ]]; then
        [[ "$order" =~ ^(0|[1-9][0-9]?)(,(0|[1-9][0-9]?))?$ ]] || fail_plan "Bad EIKO_GPU_ORDER"
        IFS=, read -r first second <<< "$order"
        second=${second:--1}
        ((first < ${#devices[@]} && second < ${#devices[@]} && first != second)) || fail_plan "Invalid or duplicate GPU"
    else
        for index in "${!devices[@]}"; do
            if ((first<0 || devices[index]>devices[first])); then second=$first; first=$index
            elif ((second<0 || devices[index]>devices[second])); then second=$index; fi
        done
        # Keep a comparable primary card first in hardware order.
        if ((second>=0 && second<first && devices[second]*5>=devices[first]*4)); then
            index=$first; first=$second; second=$index
        fi
    fi
    if ((first>=0)); then primary=${devices[first]}; fi
    if ((second>=0)); then secondary=${devices[second]}; fi
    gpu_ids="$first"
    if ((second>=0)); then gpu_ids="$first,$second"; fi
}

plan_accelerators() {
    if [[ "$mode" == auto ]]; then
        if ((primary>=7168 && secondary>=5120)); then mode=dual
        elif ((primary>=7168)); then mode=single
        else mode=cpu; fi
    fi
    case "$mode" in
        cpu) gpu_ids=-1; budget=0; split=none ;;
        single|hybrid)
            ((primary>=7168)) || fail_plan "Need 7168 MiB free for single-card media; use EIKO_DEVICE=cpu"
            gpu_ids=${gpu_ids%%,*}; budget=$((primary-6144)); split=none ;;
        dual)
            ((primary>=6144 && secondary>=5120)) || fail_plan "Insufficient free VRAM for two cards"
            budget=$((primary+secondary-9216))
            split="$((primary-5120)),$((secondary-4096))" ;;
        *) fail_plan "EIKO_DEVICE must be auto, cpu, single, dual or hybrid" ;;
    esac
}

plan_context() {
    local target=16384 step kv
    for step in 32768 65536 131072 262144; do
        if ((budget>=weights+step*20/1024+512)); then target=$step; fi
    done
    context=${EIKO_CONTEXT:-$target}
    [[ "$context" =~ ^[1-9][0-9]{4,5}$ ]] && ((context>=16384 && context<=262144 && context%1024==0)) ||
        fail_plan "EIKO_CONTEXT must be a multiple of 1024 between 16384 and 262144"
    kv=$((context*20/1024))
    layers=0
    if [[ "$mode" != cpu && "$mode" != hybrid ]]; then
        layers=$((budget*40/(weights+kv+512)))
        if ((layers>40)); then layers=40; fi
        if ((budget>=weights+kv+512)); then layers=99; fi
    fi
    if ((layers==99)); then ram_need=4096
    else ram_need=$((5120+(weights+kv)*(40-layers)/40)); fi
    mapping=(--no-mmap)
    # Host memory and Linux guest memory are overlapping budgets, not additive.
    host_min=$((ram_need+8192))
    guest_min=$((ram_need+2048))
    if ((layers==99 && ram_free<host_min)); then
        mapping=()
        export LLAMA_PREFETCH_LIMIT=off
    fi
}

configure_runtime() {
    local audio=0
    export CUDA_DEVICE_ORDER=PCI_BUS_ID CUDA_VISIBLE_DEVICES="$gpu_ids"
    unset OMNI_APM_CPU OMNI_VISION_CPU SML_TTS_GPU MTMD_BACKEND_DEVICE Omni_BACKEND_DEVICE
    device_args=()
    if [[ "$mode" == cpu ]]; then
        export OMNI_APM_CPU=1 OMNI_VISION_CPU=1 SML_TOKEN2WAV_DEVICE=cpu OMNI_VOC_DEVICE=cpu
        device_args=(--device none)
    else
        if [[ "$mode" == dual ]]; then
            audio=1; device_args=(--split-mode layer --tensor-split "$split")
        fi
        export SML_TTS_GPU=0 Omni_BACKEND_DEVICE=CUDA0 MTMD_BACKEND_DEVICE="CUDA$audio"
        export SML_TOKEN2WAV_DEVICE="cuda:$audio" OMNI_VOC_DEVICE="cuda:$audio"
    fi
    if [[ "${EIKO_AUDIO_CPU:-0}" == 1 ]]; then
        unset MTMD_BACKEND_DEVICE
        export OMNI_APM_CPU=1
    fi
}

plan_runtime() {
    mode=${EIKO_DEVICE:-auto}
    weights=$(( ($(stat -c %s "$model")+1048575)/1048576 ))
    ram_free=$(awk '/^MemAvailable:/ {print int($2/1024)}' /proc/meminfo)
    host_free=${EIKO_HOST_FREE_MIB:-$ram_free}
    [[ "$host_free" =~ ^[1-9][0-9]*$ ]] || fail_plan "Invalid host memory estimate"
    read_devices
    choose_devices
    plan_accelerators
    plan_context
    configure_runtime
}


check_memory() {
    if ((host_free<host_min || ram_free<guest_min)); then
        fail_plan "Need free host/guest RAM of ${host_min}/${guest_min} MiB including headroom. Reduce context, use more GPU offload, or free memory."
    fi
}
