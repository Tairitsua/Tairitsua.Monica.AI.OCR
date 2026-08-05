using Monica.Core.Modularity.Extensions;
using Monica.Modules;
using Tairitsua.Monica.AI.OCR.Modules;
using Tairitsua.Monica.AI.OCR.PaddleOCR.Modules;
using Tairitsua.Monica.AI.OCR.UI.Modules;

var builder = WebApplication.CreateBuilder(args);

static Uri ReadServiceAddress(IConfiguration configuration, string key, string fallback) =>
    new(configuration[key] ?? fallback, UriKind.Absolute);

var ocrV6Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PPOcrV6:BaseAddress",
    "http://127.0.0.1:8080/");
var structureV3Address = ReadServiceAddress(
    builder.Configuration,
    "PaddleOCR:Processors:PPStructureV3:BaseAddress",
    "http://127.0.0.1:8082/");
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

    monica.AddOcr()
        .AddPaddleOcrV6(options => options.BaseAddress = ocrV6Address)
        .AddPaddleStructureV3(options => options.BaseAddress = structureV3Address)
        .AddPaddleOcrVl16(options => options.BaseAddress = ocrVl16Address);
    monica.AddOcrUI();
    monica.AddUIShell()
        .AddRouteRedirect("/", "/ai-ocr");
});

var app = builder.Build();
app.UseMonica();
app.MapMonica();
app.Run();
