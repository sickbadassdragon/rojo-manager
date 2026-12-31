#!/bin/sh
# Opens the installer window. To install without one, see: ./install.sh --help
here=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd) || exit 1
[ -x "$here/RojoManager" ] || chmod +x "$here/RojoManager"
exec "$here/RojoManager" install "$@"
