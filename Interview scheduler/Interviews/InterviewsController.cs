using System.Diagnostics;
using InterviewScheduler.Auth;
using InterviewScheduler.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace InterviewScheduler.Interviews;

/// <summary>
/// A candidate's interviews. Every endpoint requires a signed-in user with an organisation
/// (the fallback authorisation policy in Program.cs), and sees only that organisation's data.
/// </summary>
[ApiController]
[Route("api/candidates/{candidateId:guid}/interviews")]
[Produces("application/json")]
public sealed class InterviewsController(InterviewService interviews) : ControllerBase
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string IdempotentReplayedHeader = "Idempotent-Replayed";

    /// <summary>Lists the candidate's interviews: when each one is and who is interviewing.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<InterviewResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<InterviewResponse>>> List(Guid candidateId, CancellationToken cancellationToken)
    {
        var result = await interviews.GetForCandidateAsync(candidateId, cancellationToken);
        return result is null ? CandidateNotFound() : Ok(result);
    }

    /// <summary>
    /// Books an interview for the candidate and notifies the hiring manager by email and SMS.
    /// Send an Idempotency-Key header to make retries safe: a repeat with the same key in the same organisation gets
    /// the first response back (with "Idempotent-Replayed: true") instead of a second booking.
    /// </summary>
    [HttpPost]
    [Authorize(Policy = AuthorizationPolicies.BookInterviews)]
    [EnableRateLimiting(RateLimitPolicies.BookingPerOrganisation)]
    [Consumes("application/json")]
    [ProducesResponseType<InterviewResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<InterviewResponse>> Book(
        Guid candidateId,
        BookInterviewRequest request,
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        // Read the raw header: model binding turns an empty value into null, which would silently drop the client's
        // retry protection. Present but empty, or sent more than once, is invalid.
        _ = idempotencyKey; // declared for the OpenAPI description
        string? key = Request.Headers.TryGetValue(IdempotencyKeyHeader, out var values)
            ? (values.Count == 1 ? values[0] ?? string.Empty : string.Empty)
            : null;

        var result = await interviews.BookAsync(candidateId, request, key, cancellationToken);

        if (result is BookingResult.Booked { Replayed: true })
        {
            Response.Headers[IdempotentReplayedHeader] = "true";
        }

        ActionResult response = result switch
        {
            BookingResult.Booked booked => CreatedAtAction(nameof(List), new { candidateId }, booked.Interview),
            BookingResult.CandidateNotFound => CandidateNotFound(),
            BookingResult.Invalid invalid => ValidationProblem(new ValidationProblemDetails(
                new Dictionary<string, string[]> { [invalid.Field] = [invalid.Error] })),
            BookingResult.InterviewerUnavailable => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The interviewer already has an interview that overlaps that time."),
            BookingResult.CandidateUnavailable => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The candidate already has an interview that overlaps that time."),
            BookingResult.ScheduleContended => ScheduleContended(),
            BookingResult.IdempotencyKeyReused => Problem(
                statusCode: StatusCodes.Status422UnprocessableEntity,
                title: "This Idempotency-Key was already used for a different request."),
            BookingResult.NotPermitted => Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Only recruiters and hiring managers of this organisation can book interviews."),
            _ => throw new UnreachableException($"Unhandled booking result {result.GetType().Name}."),
        };
        return response;
    }

    /// <summary>
    /// Not a conflict with the request: the schedules kept changing under concurrent bookings, and the same request is
    /// likely to succeed shortly. 503 with Retry-After tells clients (and their retry policies) exactly that.
    /// </summary>
    private ObjectResult ScheduleContended()
    {
        Response.Headers.RetryAfter = "1";
        return Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "The schedule changed while booking. Retry the same request after the time in the Retry-After header.");
    }

    private ObjectResult CandidateNotFound() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Candidate not found.");
}
