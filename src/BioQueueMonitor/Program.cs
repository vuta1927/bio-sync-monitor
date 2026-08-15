using BioQueueMonitor.Alerts;
using BioQueueMonitor.Configuration;
using BioQueueMonitor.Data;
using BioQueueMonitor.Web.Api;
using BioQueueMonitor.Web.Pages;
using BioQueueMonitor.Workers;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddOptions<SettingsOptions>()
    .Configure(options => options.Load(builder.Configuration))
    .Validate(options => options.IsValid(out _), "invalid configuration; check required fields and bounds")
    .ValidateOnStart();
builder.Services.AddRazorPages(options => options.Conventions.ConfigureFilter(new RazorPageBasicAuthFilter()));
builder.Services.AddMonitorData(builder.Environment);
builder.Services.AddMonitorAlerts(builder.Configuration, builder.Environment);
builder.Services.AddMonitorWorkers(builder.Configuration, builder.Environment);
builder.Services.AddConfigApi();

var app = builder.Build();

app.UseStaticFiles();

app.MapHealthzEndpoint();
app.MapMonitorApi();
app.MapConfigApi();
app.MapRazorPages();

app.Run();
