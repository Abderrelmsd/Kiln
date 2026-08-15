using Microsoft.Extensions.Options;

namespace Kiln;

public sealed class KilnOptions
{
    public const string SectionName = "Kiln";
    /// <summary>QuestPDF is free under its Community licence (small organisations, OSS) and needs a paid one otherwise — check the licence that applies to you and set this accordingly.</summary>
    public QuestPdfLicense PdfLicense { get; set; } = QuestPdfLicense.Community;
    public int MaxTemplateBytes { get; set; } = 512 * 1024;
    public int MaxOutputBytes { get; set; } = 50 * 1024 * 1024;
    public int MaxBlocks { get; set; } = 1000;
    public int MaxPdfTableRows { get; set; } = 5_000;
    public int MaxXlsxRows { get; set; } = 200_000;
    public int MaxCsvRows { get; set; } = 1_000_000;
    public int MaxImageBytes { get; set; } = 5 * 1024 * 1024;
    /// <summary>Scriban loop iterations per render (bounds runaway templates).</summary>
    public int TemplateLoopLimit { get; set; } = 100_000;
    public int TemplateRecursionLimit { get; set; } = 50;
    public TimeSpan RenderTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public string DefaultLocale { get; set; } = "en-US";
    public int PngDpi { get; set; } = 144;
}

public enum QuestPdfLicense { Community, Professional, Enterprise }

internal sealed class KilnOptionsValidator : IValidateOptions<KilnOptions>
{
    public ValidateOptionsResult Validate(string? name, KilnOptions o)
    {
        var errors = new List<string>();
        if (o.MaxTemplateBytes < 1024) errors.Add("MaxTemplateBytes must be at least 1024.");
        if (o.MaxOutputBytes < 1024) errors.Add("MaxOutputBytes must be at least 1024.");
        if (o.TemplateLoopLimit < 1 || o.TemplateRecursionLimit < 1) errors.Add("Template limits must be positive.");
        if (o.RenderTimeout <= TimeSpan.Zero) errors.Add("RenderTimeout must be positive.");
        try { System.Globalization.CultureInfo.GetCultureInfo(o.DefaultLocale); } catch (System.Globalization.CultureNotFoundException) { errors.Add($"DefaultLocale '{o.DefaultLocale}' is not a culture."); }
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
