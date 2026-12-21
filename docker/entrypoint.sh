#!/bin/bash
# ABeat container start: prepare the three bind-mountable folders, install the analysis runtime in the
# background (docker/provision.py; the web UI is up meanwhile and shows its progress), run the server.
#   /data     songs, analyses, generated maps, playlists, settings
#   /models   downloaded ML models (beat_this, Demucs, Whisper, BS-RoFormer)
#   /runtime  Python, the worker environment for the accelerator, ArcViewer, uv cache
# Runs as ABEAT_UID:ABEAT_GID (default: the image's "app" user) so files in bind mounts belong to you.
set -euo pipefail

uid=${ABEAT_UID:-$(id -u app)}
gid=${ABEAT_GID:-$(id -g app)}

for d in /data /models /runtime; do
  mkdir -p "$d"
  if [ "$(id -u)" = 0 ] && [ "$(stat -c %u "$d")" != "$uid" ]; then chown "$uid:$gid" "$d"; fi
done

# setpriv arguments to drop root (empty when not root): keep access to GPU device nodes (render/video groups
# of /dev/kfd and the /dev/dri character devices; never root's group, which /dev/dri/by-path and similar folders
# carry), since the server starts the analysis worker
priv=()
if [ "$(id -u)" = 0 ]; then
  groups=$(find /dev/kfd /dev/dri -maxdepth 1 -type c -printf '%G\n' 2>/dev/null | grep -vx 0 | sort -u | paste -sd, - || true)
  priv=(setpriv --reuid "$uid" --regid "$gid")
  if [ -n "$groups" ]; then priv+=(--groups "$groups"); else priv+=(--clear-groups); fi
fi

as_user() { ${priv[@]+"${priv[@]}"} "$@"; }

export HOME=/runtime/home TORCH_HOME=/models/torch HF_HOME=/models/hf XDG_CACHE_HOME=/models/cache \
       ABEAT_SEPARATOR_MODELS=/models/separator NUMBA_CACHE_DIR=/runtime/numba \
       UV_PYTHON_INSTALL_DIR=/runtime/python UV_CACHE_DIR=/runtime/uv-cache UV_PYTHON_PREFERENCE=only-managed \
       ABEAT_RUNTIME_STATUS=/runtime/status.json ABEAT_ARCVIEWER_DIR=/runtime/arcviewer
as_user mkdir -p "$HOME" /runtime/arcviewer

rm -f /runtime/status.json
as_user uv run --no-project --python 3.12 /opt/abeat/docker/provision.py &

exec ${priv[@]+"${priv[@]}"} dotnet /opt/abeat/app/Abeat.Web.dll "$@"
