# Source this from Git Bash (runall.sh does) so `dotnet` and the harness exe find .NET.
# - `dotnet` comes from PATH, else DOTNET_ROOT, else a per-user install in %LOCALAPPDATA%\Microsoft\dotnet. PATH gets
#   the bash form of the folder ("C:" would split it at the colon).
# - The harness exe finds a machine-wide .NET by itself, but a per-user one only through DOTNET_ROOT, which is set for
#   that case only: pointing it at a machine-wide folder would send an x64 exe to an x86 or arm64 .NET.
if ! command -v dotnet >/dev/null; then
  for candidate in "$DOTNET_ROOT" "$LOCALAPPDATA/Microsoft/dotnet"; do
    if [ -n "$candidate" ] && [ -x "$candidate/dotnet.exe" ]; then
      export PATH="$(cygpath -u "$candidate"):$PATH"
      break
    fi
  done
fi
if [ -z "$DOTNET_ROOT" ] && [ -n "$LOCALAPPDATA" ] && command -v dotnet >/dev/null; then
  per_user="$(cygpath -u "$LOCALAPPDATA/Microsoft/dotnet")"
  found="$(cygpath -u "$(dirname "$(command -v dotnet)")")"
  if [ "${found,,}" = "${per_user,,}" ]; then
    export DOTNET_ROOT="$(cygpath -w "$per_user")"
  fi
fi
