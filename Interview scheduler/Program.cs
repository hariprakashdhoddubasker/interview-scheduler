using InterviewScheduler.Auth;
using InterviewScheduler.Health;
using InterviewScheduler.Idempotency;
using InterviewScheduler.Interviews;
using InterviewScheduler.Notifications;
using InterviewScheduler.Observability;
using InterviewScheduler.Outbox;
using InterviewScheduler.Persistence;
using InterviewScheduler.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<CorrelationContext>();
builder.Services.AddTenantAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddSchedulerDatabase(builder.Configuration);
builder.Services.AddNotifications(builder.Configuration);
builder.Services.AddOutbox(builder.Configuration);
builder.Services.AddIdempotency(builder.Configuration);
builder.Services.AddScoped<InterviewService>();
builder.Services.AddSingleton<BookingMetrics>();
builder.Services.AddSchedulerRateLimiting(builder.Configuration);

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddSchedulerHealthChecks();
builder.Services.AddSchedulerTelemetry(builder.Configuration);

var app = builder.Build();

await app.InitialiseDatabaseAsync();

// First, so every log line and span of the request, error responses included, carries the correlation id.
app.UseCorrelationId();
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseHttpsRedirection();
app.UseAuthentication();

// After authentication, so requests are counted against the organisation on the token; before authorisation, so a
// flood is turned away before the booking policy's database lookup.
app.UseRateLimiter();
app.UseAuthorization();

app.MapControllers();
app.MapSchedulerHealthChecks();

await app.RunAsync();

/// <summary>Entry point; public so the integration tests can host the app.</summary>
public partial class Program;
