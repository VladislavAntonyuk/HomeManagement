#!/usr/bin/env bash
# Downloads the RKLLM runtime and the language model of the daily report into ~/rkllm.
# The analytics device loads them itself, on the RK3588 NPU, only while it writes a report.
# Run on the hub machine by deploy.ps1 -Llm. It is idempotent: downloaded files that match are kept.
set -euo pipefail

target="$HOME/rkllm"
runtime_url="https://github.com/airockchip/rknn-llm/raw/release-v1.2.3/rkllm-runtime/Linux/librkllm_api/aarch64/librkllmrt.so"
# Qwen3-1.7B, w8a8, converted with RKLLM Toolkit 1.2.3 for a 4096-token context; about 2 GB in memory.
model_repo="${LLM_REPO:-GatekeeperZA/Qwen3-1.7B-RKLLM-v1.2.3}"
model_file="${LLM_FILE:-Qwen3-1.7B-w8a8-rk3588.rkllm}"
model_sha256="${LLM_SHA256:-52219492d52ea3ec4a7143770ab1e394fb8c339caceb4002f3c7659da3e735eb}"

echo "Board: $(tr -d '\0' < /proc/device-tree/model 2>/dev/null || echo unknown)"
# RKLLM 1.2.3 needs the NPU driver 0.9.6 or newer.
echo "NPU driver: $(sudo cat /sys/kernel/debug/rknpu/version 2>/dev/null || echo unknown)"
free -h
mkdir -p "$target"

if [ ! -f "$target/librkllmrt.so" ]; then
    echo "Downloading the RKLLM runtime 1.2.3..."
    curl -fL --retry 5 -o "$target/librkllmrt.so.part" "$runtime_url"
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
