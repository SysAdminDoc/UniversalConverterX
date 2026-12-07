# UniversalConverterX: Product Roadmap

**Status:** v2.36.2 · 212 sidecar engines · 465 presets · 55 registered UI routes

Actionable work only. Historical and completed roadmap material is archived in CHANGELOG.md; blocked work is kept in Roadmap_Blocked.md.

## Tool downloads and offline links

- **vips source.** The `vips` entry points at libvips/libvips releases, which carry no Windows build. Point it at libvips/build-win64-mxe and pin that zip's size and SHA-256.
- **libheif on Windows.** Upstream ships no Windows binary, so the offline links can only offer the project page. Find a Windows build that can be pinned, or build one, and until then say in the tool list that there's no download.
- **libjxl on Linux.** The Linux asset is a `.tar.lz`, which the extractor can't open. Add lzip support or pick another asset.
- **Install missing tools.** The bulk install counts tools that only come as an installer as failures. Report them as "needs the installer" with the link instead.
- **CLI tool list.** `ucx tools list` and `check` only know 10 tools, while the app's catalog has more. Read both from the same catalog.
- **Background Remover download errors.** A failed model download shows its message, then the page refresh replaces it with the generic status. Keep the failure text until the next action.
- **"Search system tools" is half wired.** `SearchSystemTools` only gates `ToolManager` and one `ConverterPage` lookup. Every converter's own lookup (`BaseConverterStrategy.GetExecutablePath` walks the PATH, and LibreOffice, Calibre, Inkscape and Ghostscript list Program Files paths) and `ucx tools check` use the PC's tools regardless; seen with `ucx config set search-system-tools false` on 2026-12-07. Pass the setting into the converters, honor it in the CLI, and add a switch for it in Settings, so a portable copy can stick to its own tools.
- **Leaving portable mode.** Turning it off goes back to the profile folder's data from before the switch, and the settings and history gathered while portable stay in `data`. Copy them back on the first start after the switch when the profile's copy is older, keeping the profile's files as backups.

## Localization

- **German and Polish coverage.** About 43% of de-DE and pl-PL strings still fall back to English. Translate the rest with `tools/localization/extract_xaml_resources.py` output as the list. Some machine translations are wrong too, like pl-PL's "Wstępy" for Presets.
- **Simplified Chinese review.** The zh-Hans strings were machine-assisted. Have a native speaker check the Settings, Toolbox and error texts.

## Code health

- **One size formatter.** About 33 files carry their own `FormatSize`/`FormatBytes` helper. Move them onto one shared helper in Core.
- **AI engine torch and transformers pins.** GitHub lists 17 advisories against three engines' requirements: `tools/chatterboxtts` (torch 2.6.0, held there by chatterbox-tts), `tools/dia2tts` (torch 2.8.0, transformers 4.55.4) and `tools/seedvr2` (torch 2.12.1). torch 2.13.0 and transformers 5.10.0 are past every listed range. Move each engine to the newest versions it actually runs on, then run its sample job on the GPU before committing.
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
