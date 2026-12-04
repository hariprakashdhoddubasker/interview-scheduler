using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;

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
    /// <summary>Lists the candidate's interviews: when each one is and who is interviewing.</summary>
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<InterviewResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<InterviewResponse>>> List(Guid candidateId, CancellationToken cancellationToken)
    {
        var result = await interviews.GetForCandidateAsync(candidateId, cancellationToken);
        return result is null ? CandidateNotFound() : Ok(result);
    }

    /// <summary>Books an interview for the candidate and notifies the hiring manager by email and SMS.</summary>
    [HttpPost]
    [Consumes("application/json")]
    [ProducesResponseType<InterviewResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<InterviewResponse>> Book(
        Guid candidateId, BookInterviewRequest request, CancellationToken cancellationToken)
    {
        var result = await interviews.BookAsync(candidateId, request, cancellationToken);

        ActionResult response = result switch
        {
            BookingResult.Booked booked => CreatedAtAction(nameof(List), new { candidateId }, booked.Interview),
            BookingResult.CandidateNotFound => CandidateNotFound(),
            BookingResult.Invalid invalid => ValidationProblem(new ValidationProblemDetails(
                new Dictionary<string, string[]> { [invalid.Field] = [invalid.Error] })),
            BookingResult.InterviewerUnavailable => Problem(
                statusCode: StatusCodes.Status409Conflict,
                title: "The interviewer already has an interview at that time."),
            BookingResult.UnknownUser => Problem(
                statusCode: StatusCodes.Status403Forbidden,
                title: "Your account is not a user of this organisation."),
            _ => throw new UnreachableException($"Unhandled booking result {result.GetType().Name}."),
        };
        return response;
    }

    private ObjectResult CandidateNotFound() =>
        Problem(statusCode: StatusCodes.Status404NotFound, title: "Candidate not found.");
}
