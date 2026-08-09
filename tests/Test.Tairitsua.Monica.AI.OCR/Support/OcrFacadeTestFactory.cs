using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Tairitsua.Monica.AI.OCR.Abstractions;
using Tairitsua.Monica.AI.OCR.Facades;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.Services;
using Tairitsua.Monica.AI.OCR.Services.Support;

namespace Test.Tairitsua.Monica.AI.OCR.Support;

internal static class OcrFacadeTestFactory
{
    internal static OcrRecognitionFacade CreateRecognitionFacade(
        IOcrProcessorCatalog catalog,
        ModuleOcrOption? options = null)
    {
        var resolver = CreateResolver(catalog, options);
        return new OcrRecognitionFacade(
            new OcrRecognitionService(resolver),
            NullLogger<OcrRecognitionFacade>.Instance);
    }

    internal static DocumentParsingFacade CreateDocumentParsingFacade(
        IOcrProcessorCatalog catalog,
        ModuleOcrOption? options = null)
    {
        var resolver = CreateResolver(catalog, options);
        return new DocumentParsingFacade(
            new DocumentParsingService(resolver),
            NullLogger<DocumentParsingFacade>.Instance);
    }

    private static OcrProcessorResolver CreateResolver(
        IOcrProcessorCatalog catalog,
        ModuleOcrOption? options) =>
        new(catalog, Options.Create(options ?? new ModuleOcrOption()));
}
