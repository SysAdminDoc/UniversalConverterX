namespace UniversalConverterX.UI.Services;

/// <summary>
/// One model pack listed in Settings.
/// </summary>
/// <param name="Id">Stable id for the row.</param>
/// <param name="Engine">Feature the pack belongs to, shown under its name.</param>
/// <param name="Spec">Sidecar ops that describe and import it.</param>
internal sealed record ModelPackEntry(string Id, string Engine, ModelPackOfflineSpec Spec);

/// <summary>
/// Every model pack an AI engine can install from carried files. The argument
/// lists match each sidecar's <c>model-source</c> and <c>import-model</c> ops
/// (or the shader and runtime equivalents).
/// </summary>
internal static class ModelPackCatalog
{
    public static IReadOnlyList<ModelPackEntry> All()
    {
        var backgroundRemoval = AppLocalizer.Get("Background removal");
        var upscaling = AppLocalizer.Get("Image upscaling");
        var colorize = AppLocalizer.Get("Colourisation");
        var speech = AppLocalizer.Get("Speech to text");
        var voice = AppLocalizer.Get("Text to speech");
        var video = AppLocalizer.Get("Video enhancement");

        var entries = new List<ModelPackEntry>
        {
            new("alphacut", backgroundRemoval, new ModelPackOfflineSpec(
                "alphacut", AppLocalizer.Get("U2Net Human Seg (video)"),
                ["--model-source"],
                path => ["--import-model", path, "--accept-license"])),
        };

        foreach (var (backend, title) in new[]
        {
            ("birefnet", "BiRefNet"),
            ("birefnet-portrait", "BiRefNet Portrait"),
            ("birefnet-matting", "BiRefNet Matting"),
            ("rmbg2", "RMBG 2.0"),
            ("rmbg14", "RMBG 1.4"),
        })
        {
            entries.Add(new ModelPackEntry($"bgremove-{backend}", backgroundRemoval, new ModelPackOfflineSpec(
                "bgremove", title,
                ["model-source", "--backend", backend],
                path => ["import-model", "--backend", backend, "--from", path, "--accept-license"])));
        }

        entries.Add(new ModelPackEntry("colorize-classic", colorize, ColorizeSpec("classic", AppLocalizer.Get("Colourisation model"))));
        entries.Add(new ModelPackEntry("colorize-ddcolor", colorize, ColorizeSpec("ddcolor-temporal", AppLocalizer.Get("DDColor temporal model"))));

        entries.Add(new ModelPackEntry("parakeet", speech, new ModelPackOfflineSpec(
            "parakeet-stt", "NVIDIA Parakeet TDT v3",
            ["model-source"],
            path => ["import-model", "--from", path, "--accept-license"])));
        entries.Add(new ModelPackEntry("diarization", speech, new ModelPackOfflineSpec(
            "whisper-stt", AppLocalizer.Get("Offline speaker model"),
            ["model-source"],
            path => ["import-model", "--from", path, "--accept-license"])));

        entries.Add(new ModelPackEntry("chatterbox", voice, new ModelPackOfflineSpec(
            "chatterboxtts", "Chatterbox Turbo",
            ["model-source"],
            path => ["import-model", "--from", path, "--accept-license"])));
        entries.Add(new ModelPackEntry("dia2", voice, new ModelPackOfflineSpec(
            "dia2tts", "Dia2 1B",
            ["model-source"],
            path => ["import-model", "--from", path, "--accept-license"])));

        entries.Add(new ModelPackEntry("seedvr2", video, new ModelPackOfflineSpec(
            "seedvr2", AppLocalizer.Get("SeedVR2 restoration pack"),
            ["model-source"],
            path => ["import-model", "--from", path, "--accept-license"])));
        entries.Add(new ModelPackEntry("anime4k", video, new ModelPackOfflineSpec(
            "anime-upscale", AppLocalizer.Get("Anime4K shader pack"),
            ["shaders-source"],
            path => ["import-shaders", "--from", path, "--accept-license"])));
        entries.Add(new ModelPackEntry("videotag", video, new ModelPackOfflineSpec(
            "videotag", AppLocalizer.Get("Video tagging model"),
            ["model-source"],
            path => ["import-model", "--from", path, "--accept-license"])));

        foreach (var (model, title) in new[]
        {
            ("real-esrgan-x4plus", "Real-ESRGAN x4plus"),
            ("real-esrgan-anime", "Real-ESRGAN x4plus anime 6B"),
            ("real-esrnet-x4", "Real-ESRNet x4plus"),
            ("swinir-x4", "SwinIR-M x4"),
            ("swinir-large-x4", "SwinIR-L x4"),
            ("scunet", "SCUNet"),
        })
        {
            entries.Add(new ModelPackEntry($"superres-{model}", upscaling, new ModelPackOfflineSpec(
                "superres", title,
                ["model-source", "--model", model],
                path => ["import-model", "--model", model, "--from", path, "--accept-license"])));
        }

        entries.Add(new ModelPackEntry("facerestore", upscaling, new ModelPackOfflineSpec(
            "facerestore", "GFPGAN v1.4",
            ["model-source", "--model", "gfpgan-v1.4"],
            path => ["import-model", "--model", "gfpgan-v1.4", "--from", path, "--accept-license"])));
        entries.Add(new ModelPackEntry("gainmap", AppLocalizer.Get("UltraHDR gain maps"), new ModelPackOfflineSpec(
            "gainmap", AppLocalizer.Get("Gain map runtime"),
            ["runtime-source"],
            path => ["import-runtime", "--from", path, "--accept-licenses"])));

        return entries;
    }

    /// <summary>The ops for one catalog id.</summary>
    public static ModelPackOfflineSpec Spec(string id) =>
        All().First(entry => entry.Id == id).Spec;

    private static ModelPackOfflineSpec ColorizeSpec(string tier, string title) => new(
        "colorize", title,
        ["model-source", "--tier", tier],
        path => ["import-model", "--tier", tier, "--from", path, "--accept-license"]);
}
