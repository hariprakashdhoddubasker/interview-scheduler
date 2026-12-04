using InterviewScheduler.Auth;
using InterviewScheduler.Interviews;
using InterviewScheduler.Notifications;
using InterviewScheduler.Outbox;
using InterviewScheduler.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTenantAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddSchedulerDatabase(builder.Configuration);
builder.Services.AddNotifications(builder.Configuration);
builder.Services.AddOutbox(builder.Configuration);
builder.Services.AddScoped<InterviewService>();

builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks();

var app = builder.Build();

await app.InitialiseDatabaseAsync();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health").AllowAnonymous();

await app.RunAsync();

/// <summary>Entry point; public so the integration tests can host the app.</summary>
public partial class Program;
