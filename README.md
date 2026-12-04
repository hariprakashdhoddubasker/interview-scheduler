# Interview Scheduler

A multi-tenant ASP.NET Core (.NET 10) service for booking candidate interviews. Each booking notifies the organisation's hiring manager(s) by email and SMS.

## Run

```
dotnet run --project "Interview scheduler" --launch-profile http
dotnet test
```

Development uses SQLite (`interview-scheduler.dev.db`) and seeds two demo organisations. Instead of a bearer token, it signs you in from the `X-Org-Id` / `X-User-Id` headers. Try the requests in `Interview scheduler/Interview scheduler.http`.

## API

| Method | Route | Result |
|---|---|---|
| GET | `/api/candidates/{candidateId}/interviews` | 200 with the interviews in time order, each with its interviewer. 404 if the candidate is not in your organisation. |
| POST | `/api/candidates/{candidateId}/interviews` | 201 when booked. 400 for invalid input or a past time. 404 for an unknown candidate. 409 if the interviewer is already booked at that time. 403 if your user is not in your organisation. |

POST body:

```json
{
  "interviewerId": "…",
  "scheduledAt": "2027-01-15T09:30:00Z",
  "candidateEmail": "carl@example.com",
  "candidatePhone": "+447700900123"
}
```

`scheduledAt` must end in `Z` or carry an offset. A time with no zone is refused rather than guessed.

## Design

**Tenant isolation, in three layers.**
1. `TenantContext(OrgId, UserId)` comes from the signed-in user's `org_id` and `sub` claims. A global EF Core query filter limits every tenant-owned entity to that organisation. With no tenant the filter matches nothing, so a missing tenant fails closed.
2. `SaveChanges` refuses to write a row of another organisation, or any tenant row when there is no tenant.
3. Foreign keys are composite `(OrgId, Id)`, so the database rejects an interview that points at another organisation's candidate or user.

Another organisation's candidate returns 404, not 403, so its existence is not revealed.

**Transactional outbox for notifications.** The interview, the candidate's contact details and one email and one SMS message per hiring manager are saved in a single transaction. A background `OutboxProcessor` delivers them to `https://notify.internal/email` and `/sms`:
- An outage at the notify service never fails a booking.
- A booking is never saved without its notifications.
- Retries use exponential backoff with jitter; a message is dead-lettered after `Outbox:MaxAttempts` failures (`AttemptCount`, `LastError`).
- Several instances can run safely. A batch is claimed with a conditional UPDATE and a lease, so each message is held by one instance at a time.
- Delivery is at-least-once. The `Idempotency-Key` header (the outbox message id) lets the notify service drop a duplicate.

**Production configuration.** Use SQL Server with the migrations in `Persistence/Migrations` (`dotnet ef database update`) and JWT bearer authentication (`Authentication:JwtBearer:Authority` / `Audience`). The service refuses to start if the development header sign-in or the demo data is enabled outside Development.

## Changes to the given data model

- `Interview.InterviewId` is read as **`InterviewerId`**, the user running the interview. `CreatedAtUtc` was added.
- `User` gained **`Name`, `Email` and `Phone`**. The hiring manager has to be emailed and texted, and the interviewer has to be shown by name.
- `OutboxMessage` gained **`AttemptCount`, `NextAttemptAtUtc`, `LockToken` and `LastError`** for retries and multi-instance delivery.

## Not done yet

- Interviews have no duration, so only an identical start time counts as a clash.
- No role-based permissions: any user in the organisation can book.
- There are no endpoints to cancel or reschedule an interview.
- There is no idempotency key on POST, so a client retry can create a second booking at a different time.
- Dead-lettered outbox messages have no alerting or replay tool.
- The candidate's contact details are overwritten on each booking, with no history kept.
