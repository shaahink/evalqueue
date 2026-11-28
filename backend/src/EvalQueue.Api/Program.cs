using System.Text.Json.Serialization;
using EvalQueue.Api.Hosting;
using EvalQueue.Api.Jobs;
using EvalQueue.Api.Realtime;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddEvalQueue();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseMiddleware<RequestBodyLimitMiddleware>();

// The OpenAPI document is the contract the frontend generates its client from (docs/api-contracts.md).
if (!app.Environment.IsProduction())
{
    app.MapOpenApi();
}

if (app.Environment.IsDevelopment())
{
    app.MapScalarApiReference();
}

app.MapHealthChecks("/health");
app.MapJobEndpoints();
app.MapHub<JobsHub>(JobsHub.Path);

app.Run();
