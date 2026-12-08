# UniversalConverterX — Blocked Roadmap Items

Items that cannot proceed without external input, credentials, hardware, or upstream dependencies.

---

### 66. FFmpeg 8.1 D3D12 Hardware Validation

The opt-in VideoCrush path now probes one real frame through D3D12 decode,
optional `deinterlace_d3d12`, `scale_d3d12`, and D3D12 encode before running a
job. Probe failure falls back automatically to software BWDIF/scaling and the
original software encoder. Argument-planning tests and a headless smoke prove
the fallback on the available machine.

Impact: 3 · Effort: 2 · Type: platform + leapfrog

**Blocker:** Successful zero-copy execution still requires a GPU/driver whose
Direct3D 12 video engine supports the requested decoder, video-processor
filters, and encoder together. The available RTX 4070 SUPER exposes the FFmpeg
components but rejects the runtime processor/encode path, so only the guarded
fallback can be verified here. Run the same smoke on a supporting device to
capture positive-path evidence; no product code or fallback work remains.

Re-tested 2026-12-07 on the RTX 4070 SUPER with driver 610.88 and the bundled FFmpeg 8.1.2: `hwupload` into a D3D12 frame still fails with EINVAL before `scale_d3d12` or `h264_d3d12va` run, so only the fallback can be shown here.

---

### 47. Qualcomm QNN On-Device Validation

The repository now cross-publishes ARM64-native apphosts for the CLI, WinUI
app, Explorer shell extension COM host, and FFmpeg proxy. A PE-header gate
verified all four as ARM64 and emitted an explicit sidecar architecture report;
the 32 currently installed frozen sidecars are x64 and therefore require
Windows x64 emulation or an ARM64 rebuild. `ucx tools qnn --json` probes a local
ARM64 Python/ONNX Runtime environment and fails closed unless it exposes
`QNNExecutionProvider`.

The generic Intel NPU candidate was qualified on 2026-07-17 and does not
justify a separate acceleration backend. On an Intel Core Ultra 9 285 with
Intel AI Boost, OpenVINO 2026.2 reported the NPU ready, but Windows App SDK
2.2 `VideoScaler` reported `NotSupportedOnCurrentSystem`. Five warmed trials
of the same eight-layer 192x192 convolution workload produced median
throughput of 815 frames/s on the NPU (four asynchronous requests) versus
1,510 frames/s through ONNX Runtime 1.22 CUDA on an RTX 4070 SUPER (one
request). CUDA was 1.85x faster, so UCX keeps its existing CUDA and portable
fallback paths instead of adding an Intel-only runtime for lower throughput.

Impact: 2 · Effort: 4 · Type: platform

**Blocker:** A Snapdragon X Elite / X Plus device is required to run the final
QNN inference smoke, launch the native WinUI build, and exercise representative
x64-emulated and ARM64 Python sidecars. The available x64 host proved the
cross-publish, PE architecture gate, and negative provider path but cannot
produce genuine Snapdragon runtime evidence. No remaining source/build work is
hidden behind this entry.

Re-checked 2026-12-07: still no Snapdragon device available.
---

### 134. Opus 1.6 HD interoperability validation

UCX now fails closed for explicit Opus sample rates outside the bundled
FFmpeg/libopus encoder's supported set and hides the incompatible 44.1 kHz and
96 kHz choices when Opus is selected. No user-facing Opus HD option remains.

**Blocker:** The pinned FFmpeg 8.1.2/libopus build rejects 96 kHz and exposes
only the RFC 6716 sample-rate set. Opus 1.6's experimental HD layer requires a
qext-enabled build, and the acceptance test additionally requires remux and
decode verification through two independent players. No qext-enabled FFmpeg
integration or independent player pair is present in this offline-first
repository/environment. Revisit when an upstream-integrated, pinned build and
headless player fixtures are available; no remaining UCX guard work is hidden
behind this entry.

Re-tested 2026-12-07: the bundled FFmpeg 8.1.2 libopus encoder still lists only 48000, 24000, 16000, 12000 and 8000 Hz.

---

### libheif Windows build

Settings and `ucx tools list` show libheif as having no download, the code button opens the project page, and a build someone already has still installs through **Import downloaded files** or `ucx tools import`.

**Blocker:** libheif publishes no Windows binaries. The only third-party Windows release found (vegidio/binaries-heif 26.10.1) holds libraries and headers only, with no `heif-convert` or `heif-enc` and no license. Building libheif with vcpkg and hosting the zip on this repo's releases is a published artifact, which waits on Matt's word.

---

### Gain-map runtime: the avifgainmaputil zip was never published

`tools/gainmap/runtime.bundle.json` downloads `UniversalConverterX-gainmap-runtime-v1.4.2-win-x64.zip` from this repo's v2.28.0 release (4,254,192 bytes, SHA-256 `64fe22b4…`). There's no v2.28.0 release or tag, and no other release carries the zip (checked 2026-12-07), so `download-runtime` and import can't finish and UltraHDR JPEG preservation and gain-map AVIF never get their tools. The libvips half downloads fine.

**Blocker:** `tools/gainmap/build-runtime.ps1` rebuilds the zip from libavif commit c5240fc (Visual Studio 2022 and CMake). Its hash won't match the old pin, so the manifest needs the new size and SHA-256, and the zip has to go on a GitHub release. That's a published artifact, which waits on Matt's word.
