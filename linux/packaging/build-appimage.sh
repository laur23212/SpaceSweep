#!/bin/bash
# Builds SpaceSweep-x86_64.AppImage from a relocatable Python plus the bundled
# Cairo/SDL library chain and a DejaVu font. Designed to run on an Ubuntu CI runner
# that already has libcairo2, libsdl2 and fonts-dejavu-core installed (for copying).
set -euo pipefail

ROOT="$(cd "$(dirname "${0}")/.." && pwd)"     # the linux/ directory
OUT="${1:-${ROOT}/SpaceSweep-x86_64.AppImage}"
WORK="${ROOT}/build"
APPDIR="${WORK}/AppDir"
ARCH="x86_64"

rm -rf "${WORK}"
mkdir -p "${APPDIR}/usr/bin" "${APPDIR}/usr/lib" "${APPDIR}/usr/share/fonts"

echo "==> Fetching a relocatable CPython"
PY_JSON="$(curl -fsSL https://api.github.com/repos/astral-sh/python-build-standalone/releases/latest)"
PY_URL="$(printf '%s' "${PY_JSON}" | python3 -c "import sys,json,re
data=json.load(sys.stdin)
cands=[a['browser_download_url'] for a in data['assets']
       if re.search(r'cpython-3\.(11|12)\.[0-9.]+\+[0-9]+-x86_64-unknown-linux-gnu-install_only\.tar\.gz$', a['name'])]
print(sorted(cands)[-1])")"
echo "    ${PY_URL}"
curl -fsSL "${PY_URL}" -o "${WORK}/python.tar.gz"
tar -xzf "${WORK}/python.tar.gz" -C "${WORK}"       # extracts a 'python/' dir
cp -a "${WORK}/python/." "${APPDIR}/usr/"
PYBIN="${APPDIR}/usr/bin/python3"
"${PYBIN}" -m ensurepip --upgrade >/dev/null 2>&1 || true
"${PYBIN}" -m pip install --no-warn-script-location --disable-pip-version-check -q cairocffi pysdl2

echo "==> Compiling the native scanner"
cc -O2 -o "${APPDIR}/usr/bin/sweepscan" "${ROOT}/native/sweepscan.c"

echo "==> Installing the SpaceSweep package"
SITE="$(cd "${APPDIR}"/usr/lib/python3.* && pwd)/site-packages"
cp -a "${ROOT}/spacesweep" "${SITE}/spacesweep"
rm -f "${SITE}/spacesweep/sweepscan"   # keep only the one in usr/bin

echo "==> Bundling the Cairo and SDL library chains"
# Exclude the host's own glibc, graphics drivers and windowing libs: those must
# come from the user's machine, not from us.
EXCLUDE='^(ld-linux|libc|libm|libdl|libpthread|librt|libresolv|libnsl|libutil|libBrokenLocale|libanl|libnss_|libstdc\+\+|libgcc_s|libGL|libEGL|libGLX|libGLdispatch|libOpenGL|libdrm|libX11|libXext|libXau|libXdmcp|libxcb|libxshmfence|libwayland|libgbm|libxkbcommon|libudev|libdbus|libsystemd|libasound|libpulse|libpipewire|libsndio|libglib-2|libgobject|libgio|libpcre)'
bundle_lib() {
  local lib="$1"
  ldd "${lib}" 2>/dev/null | awk '/=>/ {print $3} !/=>/ && /^\// {print $1}' | while read -r dep; do
    [ -f "${dep}" ] || continue
    local base; base="$(basename "${dep}")"
    if echo "${base}" | grep -Eq "${EXCLUDE}"; then continue; fi
    [ -f "${APPDIR}/usr/lib/${base}" ] && continue
    cp -L "${dep}" "${APPDIR}/usr/lib/${base}"
  done
}
SEEDS=()
for name in libSDL2-2.0.so.0 libcairo.so.2; do
  path="$(ldconfig -p | awk -v n="${name}" '$1==n {print $NF; exit}')"
  [ -z "${path}" ] && path="$(find /usr/lib -name "${name}" 2>/dev/null | head -1)"
  if [ -n "${path}" ] && [ -f "${path}" ]; then
    cp -L "${path}" "${APPDIR}/usr/lib/$(basename "${path}")"
    SEEDS+=("${path}")
  else
    echo "WARNING: ${name} not found on the build host"
  fi
done
# Recursively bundle dependencies (two passes catch deps-of-deps).
for _ in 1 2 3; do
  for lib in "${APPDIR}"/usr/lib/*.so*; do bundle_lib "${lib}"; done
done

echo "==> Bundling the font"
for f in DejaVuSans.ttf DejaVuSans-Bold.ttf; do
  src="$(find /usr/share/fonts -name "${f}" 2>/dev/null | head -1)"
  [ -n "${src}" ] && cp "${src}" "${APPDIR}/usr/share/fonts/${f}"
done

echo "==> AppDir metadata"
cp "${ROOT}/packaging/AppRun" "${APPDIR}/AppRun"
chmod +x "${APPDIR}/AppRun"
cp "${ROOT}/packaging/spacesweep.desktop" "${APPDIR}/spacesweep.desktop"
cp "${ROOT}/packaging/spacesweep.png" "${APPDIR}/spacesweep.png"
mkdir -p "${APPDIR}/usr/share/applications" "${APPDIR}/usr/share/icons/hicolor/256x256/apps"
cp "${APPDIR}/spacesweep.desktop" "${APPDIR}/usr/share/applications/"
cp "${APPDIR}/spacesweep.png" "${APPDIR}/usr/share/icons/hicolor/256x256/apps/"

echo "==> Running appimagetool"
if [ ! -x "${WORK}/appimagetool" ]; then
  curl -fsSL "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage" -o "${WORK}/appimagetool"
  chmod +x "${WORK}/appimagetool"
fi
ARCH="${ARCH}" "${WORK}/appimagetool" --appimage-extract-and-run --no-appstream "${APPDIR}" "${OUT}"
echo "==> Built ${OUT}"
