#!/bin/sh
set -eu
script_dir=$(CDPATH='' cd -- "$(/usr/bin/dirname -- "$0")" && pwd -P)
operation=${0##*/}
exec /usr/bin/python3 -I -B "$script_dir/service.py" "${operation%.sh}" "$@"
