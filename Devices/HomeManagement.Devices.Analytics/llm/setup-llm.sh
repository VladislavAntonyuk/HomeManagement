#!/usr/bin/env bash
# Downloads the RKLLM runtime and the language model of the daily report into ~/rkllm.
# The analytics device loads them itself, on the RK3588 NPU, only while it writes a report.
# Run on the hub machine by deploy.ps1 -Llm. It is idempotent: downloaded files that match are kept.
set -euo pipefail

target="$HOME/rkllm"
# The structs of RkllmNative.cs match this runtime version; another one needs them checked against its rkllm.h.
runtime_url="https://github.com/airockchip/rknn-llm/raw/release-v1.3.1/rkllm-runtime/Linux/librkllm_api/aarch64/librkllmrt.so"
runtime_sha256="f25e9b099db08aaacd0a3ac62b4697d3951d6ae61ae41ea09f6702cfa89eb32c"
# Qwen3.5-0.8B, w8a8, converted with RKLLM Toolkit 1.3.0, which added Qwen3.5; about 1.3 GB in memory.
model_repo="${LLM_REPO:-Qengineering/Qwen3.5-0.8B-rk3588}"
model_file="${LLM_FILE:-qwen3.5-0.8b_w8a8_rk3588.rkllm}"
model_sha256="${LLM_SHA256:-ba85edac97e8f4ed2cdf0d94a3744b5609385b4706c45677f55cdaeb465ce054}"

echo "Board: $(tr -d '\0' < /proc/device-tree/model 2>/dev/null || echo unknown)"
# RKLLM 1.3 needs the NPU driver 0.9.8 or newer.
echo "NPU driver: $(sudo cat /sys/kernel/debug/rknpu/version 2>/dev/null || echo unknown)"
free -h
mkdir -p "$target"

# A runtime of another version, e.g. an older install, is replaced.
if ! echo "$runtime_sha256  $target/librkllmrt.so" | sha256sum -c --status - 2>/dev/null; then
    echo "Downloading the RKLLM runtime 1.3.1..."
    curl -fL --retry 5 -o "$target/librkllmrt.so.part" "$runtime_url"
    echo "$runtime_sha256  $target/librkllmrt.so.part" | sha256sum -c -
    mv "$target/librkllmrt.so.part" "$target/librkllmrt.so"
fi

# The runtime needs OpenMP.
if ! ldconfig -p | grep -q libgomp.so.1; then
    sudo apt-get install -y libgomp1
fi

if [ ! -f "$target/$model_file" ]; then
    echo "Downloading $model_repo/$model_file..."
    # -C - resumes an interrupted download; the file only gets its name once it is complete and checked.
    curl -fL --retry 5 -C - -o "$target/$model_file.part" "https://huggingface.co/$model_repo/resolve/main/$model_file"
    if [ -n "$model_sha256" ]; then
        echo "$model_sha256  $target/$model_file.part" | sha256sum -c -
    fi
    mv "$target/$model_file.part" "$target/$model_file"
fi

# The device reads Llm:ModelPath, ~/rkllm/model.rkllm by default, so another model only needs another link.
ln -sfn "$target/$model_file" "$target/model.rkllm"
ls -lh "$target"
