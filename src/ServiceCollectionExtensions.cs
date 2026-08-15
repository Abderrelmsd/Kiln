using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Bedrock;
using Kiln.Data;

namespace Kiln;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the renderers (HTML, PDF, XLSX, CSV, PNG) and <see cref="IKiln"/>. Tenant templates need Silo (<c>AddSilo</c>) and Bedrock; index storage defaults to
    /// in-memory — use <see cref="AddKilnBedrockData"/> for durable references. Sets the QuestPDF licence from <see cref="KilnOptions.PdfLicense"/>.
    /// </summary>
    public static IServiceCollection AddKiln(this IServiceCollection services, Action<KilnOptions>? configure = null)
    {
        var o = services.AddOptions<KilnOptions>();
        if (configure is not null) o.Configure(configure);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<KilnOptions>, KilnOptionsValidator>());
        services.AddOptionsWithValidateOnStart<KilnOptions>();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ITemplateEngine, ScribanEngine>();
        services.TryAddSingleton<DocumentBuilder>();
        services.TryAddSingleton<IRenderer<HtmlOutput>, HtmlRenderer>();
        services.TryAddSingleton<IRenderer<CsvOutput>, CsvRenderer>();
        services.TryAddSingleton<IRenderer<XlsxOutput>, XlsxRenderer>();
        services.TryAddSingleton<IRenderer<PdfOutput>, PdfRenderer>();
        services.TryAddSingleton<IRenderer<ImageOutput>, ImageRenderer>();
        services.TryAddSingleton<IKilnTemplateIndex, InMemoryKilnTemplateIndex>();
        services.TryAddSingleton<IKilnTemplates, KilnTemplates>();
        services.TryAddSingleton<IKiln, KilnService>();
        return services;
    }

    public static IServiceCollection AddKilnBedrockData(this IServiceCollection services)
    {
        services.AddBedrockDbContext<KilnDb>();
        services.TryAddSingleton<IKilnDbFactory, BedrockKilnDbFactory>();
        services.RemoveAll<IKilnTemplateIndex>();
        services.AddSingleton<IKilnTemplateIndex, EfKilnTemplateIndex>();
        return services;
    }

    /// <summary>Ships a template with the application (available to every tenant that doesn't override the key + format).</summary>
    public static IServiceCollection AddKilnTemplate(this IServiceCollection services, string key, OutputFormat format, string content, string? description = null)
        => services.AddSingleton(new BuiltInTemplate(key, format, content, description));
}
