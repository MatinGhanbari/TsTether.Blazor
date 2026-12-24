#!/usr/bin/env bash
set -euo pipefail

# Downloads pinned native esbuild 0.28.2 (MIT) and optionally typescript 7.1.2 (Apache-2.0)
# binaries into src/TsTether.Blazor.Build/tools/runtimes/<rid>/ with SHA-512 integrity
# verification, plus third-party license/NOTICE files into tools/licenses/.
#
# Pinned versions:
#   - esbuild 0.28.2 (MIT) — verified npm dist.integrity SHA-512 hashes.
#     Note: npm does not publish a separate linux-musl-x64 package; linux-x64 is static ELF64.
#   - typescript 7.1.2 (@typescript/typescript-*, Apache-2.0) — verified npm dist.integrity
#     SHA-512 hashes, enabled with --include-tsc. Each platform tarball bundles package/lib/tsc[.exe]
#     together with all 116 lib*.d.ts files required in the same directory at runtime.
#     Verified main package reference (not needed for native binary extraction):
#       typescript@7.1.2: https://registry.npmjs.org/typescript/-/typescript-7.1.2.tgz
#       sha512-cdQgy9zeZD9/O33DgeCRmRCC2Krndfwy28I/iE3smiIe94nXIxVHOHTWDa/uVFOXVjsUlc6IWAgtn7cGAVIEog==

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
OUTPUT_ROOT="${SCRIPT_DIR}/../src/TsTether.Blazor.Build/tools/runtimes"
LICENSES_ROOT="${SCRIPT_DIR}/../src/TsTether.Blazor.Build/tools/licenses"
INCLUDE_TSC=0

ESBUILD_VERSION="0.28.2"
ESBUILD_LICENSE_URL="https://raw.githubusercontent.com/evanw/esbuild/v${ESBUILD_VERSION}/LICENSE.md"
ESBUILD_LICENSE_INTEGRITY="sha512-oQ9lr3GFGv53nYkl4A1WgBdsYLdqABglgLT15u2KH3GyGBkTT0Aa1apEyikCaWk8KOERe9SHT8f7hVezAfkAxw=="

TSC_VERSION="7.1.2"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --output-root)
      OUTPUT_ROOT="$2"
      shift 2
      ;;
    --licenses-root)
      LICENSES_ROOT="$2"
      shift 2
      ;;
    --include-tsc)
      INCLUDE_TSC=1
      shift
      ;;
    *)
      echo "Unknown argument: $1" >&2
      exit 1
      ;;
  esac
done

verify_sha512() {
  local name="$1"
  local file="$2"
  local expected="$3"
  local actual="sha512-$(openssl dgst -sha512 -binary "$file" | openssl base64 -A)"
  if [[ "$actual" != "$expected" ]]; then
    echo "Integrity mismatch for ${name}: expected '${expected}', got '${actual}'" >&2
    exit 1
  fi
  echo "[OK] ${name} (${actual})"
}

TEMP_DIR="$(mktemp -d)"
trap 'rm -rf "$TEMP_DIR"' EXIT
mkdir -p "$OUTPUT_ROOT" "$LICENSES_ROOT"

# Fetch esbuild MIT license (not included in @esbuild/* npm tarballs).
esbuild_lic="${TEMP_DIR}/LICENSE-esbuild.txt"
echo "Fetching ${ESBUILD_LICENSE_URL} ..."
curl -fsSL "$ESBUILD_LICENSE_URL" -o "$esbuild_lic"
verify_sha512 "esbuild@${ESBUILD_VERSION} LICENSE.md" "$esbuild_lic" "$ESBUILD_LICENSE_INTEGRITY"
cp "$esbuild_lic" "${LICENSES_ROOT}/LICENSE-esbuild.txt"

# Format: rid|npm_pkg|exe_name|archive_path|sri_sha512
ESBUILD_TARGETS=(
  "win-x64|win32-x64|esbuild.exe|package/esbuild.exe|sha512-5ebpxr3nWMzrL/rnUI755Jkuee0bHL/Gq0WTF9lvcpv73wAp5eu8MfBUgWK9bhWvZjj7yX8etf/8tI8Ney695g=="
  "win-arm64|win32-arm64|esbuild.exe|package/esbuild.exe|sha512-PIhhEkE9uPBleRBrQEJpUn7MBnibZzbGzYWPmY3x+YoVg/95zbjB4CxPPOQ8l5tYYM4mMaCthF8/1DIfBQQyWQ=="
  "linux-x64|linux-x64|esbuild|package/bin/esbuild|sha512-4xTZr1FUmSoQW4XIWmit3tzQrUTZM+N3P0XV8xROKYF50XfI7xeO90+1bZvNwxIufQ9hDQVRJH5YhgPVF8A/HQ=="
  "linux-arm64|linux-arm64|esbuild|package/bin/esbuild|sha512-pW4AC0P3it8c7do9MVM4p51FzHzdM/TZrerurgRcHJ2WTa1VQ1CIq18xncfpBJw4ojkiZZrKW2yIBWBP92j6Ug=="
  "osx-x64|darwin-x64|esbuild|package/bin/esbuild|sha512-uq6suIWYP37qzGddBKPw5QEQPi6HiLGsO7UmkpfyaYNQ3D+rN6w6WfwH+nuqcGXWvawGwxOEroO4YGnFh95azw=="
  "osx-arm64|darwin-arm64|esbuild|package/bin/esbuild|sha512-n4KqkOQrraxHJcgjM1RvwbigfQKIKJVpM7xp+KsxiyUSrRdIXnt73VhrPAx0fV44hgfmIVKjxMN9J1t5jySVkw=="
)

for entry in "${ESBUILD_TARGETS[@]}"; do
  IFS='|' read -r rid pkg exe archive_path integrity <<< "$entry"
  url="https://registry.npmjs.org/@esbuild/${pkg}/-/${pkg}-${ESBUILD_VERSION}.tgz"
  tgz="${TEMP_DIR}/esbuild-${pkg}-${ESBUILD_VERSION}.tgz"
  extract_dir="${TEMP_DIR}/esbuild-${rid}"
  dest_dir="${OUTPUT_ROOT}/${rid}"
  dest_exe="${dest_dir}/${exe}"

  echo "Fetching ${url} ..."
  curl -fsSL "$url" -o "$tgz"
  verify_sha512 "@esbuild/${pkg}@${ESBUILD_VERSION}" "$tgz" "$integrity"

  mkdir -p "$extract_dir" "$dest_dir"
  tar -xzf "$tgz" -C "$extract_dir"
  cp "${extract_dir}/${archive_path}" "$dest_exe"
  if [[ "$exe" != *.exe ]]; then
    chmod +x "$dest_exe"
  fi
  echo "  -> placed ${dest_exe}"
done

if [[ "$INCLUDE_TSC" -eq 1 ]]; then
  # Format: rid|npm_pkg|exe_name|sri_sha512
  TSC_TARGETS=(
    "win-x64|typescript-win32-x64|tsc.exe|sha512-SNVdGaIOq1Ju3DwgbFp6ZgO3mLjR2Glav8VZkTVcfl3yrVVnU5XXKHLHzSNuuQzh/eB72A/+ekqeJ3vr8ofvgQ=="
    "win-arm64|typescript-win32-arm64|tsc.exe|sha512-rX04yghyJ/j+MHeTZ4tF+UEGxJd5ou3vN8/MhEP1HyiGwxDx+di6AWv7jfQppBW5L31d9eIraIgkI64SDwYiFA=="
    "linux-x64|typescript-linux-x64|tsc|sha512-LSv/JtN5OWFCbptROBUlqgGaYF1f7oF8jDCvrZiGIUQJZZEfCWI6QPVzV3L/o8at0PavPSzrjVhfUPdpJvg0cg=="
    "linux-arm64|typescript-linux-arm64|tsc|sha512-zq0kYEeJC23DfgGqh8muxOJEAhNxbWpsHpjz1iSex7sO7mX5tGZsLPmIGQO7IkJPQYNLxSQRX4FHpvH094uT1w=="
    "osx-x64|typescript-darwin-x64|tsc|sha512-M6lYqP/RRk/R7qhC1/1w529Ta9j+xPmPC07VVqJffPRDcSeV6gapFu3z6kpjv8pt5D3ukjjonG7OZ+6laa4A9Q=="
    "osx-arm64|typescript-darwin-arm64|tsc|sha512-ROVgh8dtipoZEPF/9iT0KXjmSYYqEvJkE0lZ04hCOXuJM7aaZk/cqorkjTTxTg5flNNmgTkinIMKLso7xsqQAA=="
  )

  copied_ts_licenses=0
  for entry in "${TSC_TARGETS[@]}"; do
    IFS='|' read -r rid pkg exe integrity <<< "$entry"
    url="https://registry.npmjs.org/@typescript/${pkg}/-/${pkg}-${TSC_VERSION}.tgz"
    tgz="${TEMP_DIR}/${pkg}-${TSC_VERSION}.tgz"
    extract_dir="${TEMP_DIR}/tsc-${rid}"
    dest_dir="${OUTPUT_ROOT}/${rid}"

    echo "Fetching ${url} ..."
    curl -fsSL "$url" -o "$tgz"
    verify_sha512 "@typescript/${pkg}@${TSC_VERSION}" "$tgz" "$integrity"

    mkdir -p "$extract_dir" "$dest_dir"
    tar -xzf "$tgz" -C "$extract_dir"

    pkg_dir="${extract_dir}/package"
    pkg_lib_dir="${pkg_dir}/lib"
    cp "${pkg_lib_dir}/${exe}" "${dest_dir}/${exe}"
    if [[ "$exe" != *.exe ]]; then
      chmod +x "${dest_dir}/${exe}"
    fi
    if [[ -f "${pkg_lib_dir}/tsc.sig" ]]; then
      cp "${pkg_lib_dir}/tsc.sig" "${dest_dir}/tsc.sig"
    fi

    dts_count=0
    for dts in "${pkg_lib_dir}"/lib*.d.ts; do
      cp "$dts" "${dest_dir}/"
      dts_count=$((dts_count + 1))
    done
    if [[ "$dts_count" -eq 0 ]]; then
      echo "No lib*.d.ts files found in ${pkg_lib_dir}" >&2
      exit 1
    fi
    echo "  -> placed ${dest_dir}/${exe} + ${dts_count} lib*.d.ts files"

    if [[ "$copied_ts_licenses" -eq 0 ]]; then
      if [[ -f "${pkg_dir}/LICENSE" ]]; then
        cp "${pkg_dir}/LICENSE" "${LICENSES_ROOT}/LICENSE-typescript.txt"
      fi
      if [[ -f "${pkg_dir}/NOTICE.txt" ]]; then
        cp "${pkg_dir}/NOTICE.txt" "${LICENSES_ROOT}/NOTICE-typescript.txt"
      fi
      copied_ts_licenses=1
    fi
  done
fi
