# UniversalConverterX: Product Roadmap

**Status:** v2.37.0 · 212 sidecar engines · 465 presets · 55 registered UI routes

Actionable work only. Historical and completed roadmap material is archived in CHANGELOG.md; blocked work is kept in Roadmap_Blocked.md.

## Tool downloads and offline links

- **libvips 8.19.** `ToolVersionPolicy` still rejects 8.19.0, so the download stays on 8.18.8. The rejection is stale: the CVE-2026-3281 fix commit (fd28c54) is an ancestor of v8.19.0, and the 8.19.0 Windows build converts JPEG, WebP, AVIF and JXL fine with the arguments UCX passes now. Drop `RejectedVersions` (and give the policy tests that use 8.19.0 as their rejected example another case), then move the pin to 8.19.0: x64 is 19,680,104 bytes, SHA-256 `93ec360e…49e9`, arm64 is 17,875,987 bytes, `276f5ca8…ae791`. `tools/gainmap/runtime.bundle.json` moves with it (archive prefix `vips-dev-8.19/`).
- **"Search system tools" is half wired.** `SearchSystemTools` gates `ToolManager`, `ucx tools check` and one `ConverterPage` lookup. Every converter's own lookup (`BaseConverterStrategy.GetExecutablePath` walks the PATH, and LibreOffice, Calibre, Inkscape and Ghostscript list Program Files paths) uses the PC's tools regardless; seen with `ucx config set search-system-tools false` on 2026-12-07. Pass the setting into the converters and add a switch for it in Settings, so a portable copy can stick to its own tools.
- **Tool list edge cases.** On Linux and macOS, where libvips has no pinned download, `ucx tools list` still calls it a download. `rife-ncnn-vulkan` is listed as needing an installer, but it ships as a zip. `ucx tools list` creates `tools\bin` just by looking. A failed `.tar.lz` extraction always says "Install lzip", even when lzip is there and the archive is the problem.
- **Tool folder swap.** `PromoteStagedFolderAsync` moves the old tool folder aside before writing the rollback manifest. If that write throws, the old folder isn't put back.
- **Version text from the assembly.** The Home page and Settings show a version typed into each `.resw`, and five locales were still on 2.31.3 and 2.33.0. Read it from the assembly so it can't go stale.
- **Leaving portable mode.** Turning it off goes back to the profile folder's data from before the switch, and the settings and history gathered while portable stay in `data`. Copy them back on the first start after the switch when the profile's copy is older, keeping the profile's files as backups.

## Localization

- **German and Polish coverage.** About 43% of de-DE and pl-PL strings still fall back to English. Translate the rest with `tools/localization/extract_xaml_resources.py` output as the list. Some machine translations are wrong too, like pl-PL's "Wstępy" for Presets.
- **Simplified Chinese review.** The zh-Hans strings were machine-assisted. Have a native speaker check the Settings, Toolbox and error texts.

## Code health

- **One size formatter.** About 33 files carry their own `FormatSize`/`FormatBytes` helper. Move them onto one shared helper in Core.
- **AI engine torch and transformers pins.** GitHub lists 17 advisories against three engines' requirements: `tools/chatterboxtts` (torch 2.6.0, held there by chatterbox-tts), `tools/dia2tts` (torch 2.8.0, transformers 4.55.4) and `tools/seedvr2` (torch 2.12.1). torch 2.13.0 and transformers 5.10.0 are past every listed range. Move each engine to the newest versions it actually runs on, then run its sample job on the GPU before committing.
- **Contain sidecars from their first instruction.** `SidecarRunner` and `ucx serve` start a tool and only then put it in the containment job, so anything the tool launches in that gap runs outside the job and can outlive a cancel or a crash. Start the process suspended (or pass the job through `PROC_THREAD_ATTRIBUTE_JOB_LIST`), assign it, then resume it.
- **Test temp folders.** The Core tests leave `ucx-history-tests-<guid>` and other `ucx-*-tests` folders in `%TEMP%` after every run. Delete them when each test finishes.
- **Console lock file drift.** Every local build rewrites `src/UniversalConverterX.Console/packages.lock.json`. Find the package that resolves differently and pin it, so the lock file stays clean.

## Running-app visual pass (was blocked item 214)

The isolated runner now exists: `--ui-smoke` runs on a private desktop with its window transparent and offscreen. Run the full route pass with `--ui-smoke-capture-all` in light and dark, review the captures route by route, and fix what looks wrong.

## Ideas carried over from the bundled tools

These came from the standalone tools' own roadmaps when they moved into UCX. Nothing blocks them; they just haven't been picked up. Check each against what UCX already does before building it.

- **videocrush:** AI upscaling (Real-ESRGAN or Video2X) as a pre-pass, auto subtitles with Whisper during the encode, scene-detect trim suggestions with a preview, a GIF maker with palette optimization, upload to S3, R2, Backblaze or SFTP after the encode, and pausing on battery power.
- **vertigo:** wire the existing `core.diarize` module (WhisperX and pyannote) into the UI with a flow where users paste their own Hugging Face token and accept the model terms. Wire the `core.broll` planner too, with the user's own Pexels key.
- **clipforge:** waifu2x or Anime4K as an alternative upscaler, a size-target bitrate solver ("fits under 25 MB" in one pass), dropping an `.srt` on the player to preview burned subtitles, a color panel with stacked LUTs and a before/after split, watermark presets, and a small web UI for headless render boxes.
- **gifstudio:** stickers that follow a tracked point, caption suggestions from the audio, automatic thumbnail choice, batch edits across several videos, a standalone share page after export, and a plugin API for filters.
- **framesnap:** near-duplicate frame search by perceptual hash, OCR of marked frames to a text file, QR and barcode detection on the current frame, per-file scrub step sizes, syncing sessions through a cloud folder, and a side-by-side A/B viewer.
- **lipsight:** live webcam captions, languages beyond English, a large high-contrast caption mode, a mobile port, opt-in sharing of corrected transcripts, and flagging watermarks that cover the mouth.
- **heicshift:** parallel decode through a process pool, higher quality in face regions, a perceptual quality target (`--target-ssim 0.98`), a small docked window for quick conversions, a plugin folder, and an opt-in update check.
