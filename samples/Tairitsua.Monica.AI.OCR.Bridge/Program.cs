using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Modules;

var builder = WebApplication.CreateBuilder(args);
var ocrLimits = builder.Configuration.GetSection("Ocr:Limits");

static Uri ReadServiceAddress(IConfiguration configuration, string key, string fallback) =>
    new(configuration[key] ?? fallback, UriKind.Absolute);

var ocrV6Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PPOcrV6:BaseAddress",
    "http://127.0.0.1:8081/");
var structureV3Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PPStructureV3:BaseAddress",
    "http://127.0.0.1:8083/");
var ocrVl16Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PaddleOcrVl16:BaseAddress",
    "http://127.0.0.1:8084/");

builder.AddMonica(monica =>
{
    monica.ConfigureApplication(options =>
    {
        options.AppId = "monica-ocr";
        options.AppName = "Monica OCR";
    });

    var ocr = monica.AddOcr(options =>
        {
            options.MaximumInputBytes = ocrLimits.GetValue(
                nameof(options.MaximumInputBytes),
                options.MaximumInputBytes);
            options.MaximumPageCount = ocrLimits.GetValue(
                nameof(options.MaximumPageCount),
                options.MaximumPageCount);
        });
    ocr.UsePaddleOcrV6Provider(options => options.BaseAddress = ocrV6Address);
    ocr.UsePaddleStructureV3Provider(options => options.BaseAddress = structureV3Address);
    ocr.UsePaddleOcrVl16Provider(options => options.BaseAddress = ocrVl16Address);
    monica.AddOcrUI();
    monica.AddUIShell()
        .AddRouteRedirect("/", "/ai-ocr");
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
