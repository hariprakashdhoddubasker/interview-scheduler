# Interview Scheduler

A multi-tenant ASP.NET Core (.NET 10) service for booking candidate interviews. Each booking notifies the organisation's hiring manager(s) by email and SMS.

## Run

```
dotnet run --project "Interview scheduler" --launch-profile http
dotnet test
```

The tests always run on SQLite. To run the concurrency tests on SQL Server too, set `INTERVIEW_SCHEDULER_TEST_SQLSERVER` to a server connection string with no database name. Each test then gets its own database, built by the real migrations and dropped afterwards. The migration upgrade test also runs only with this variable set. Do this in CI:

```
set INTERVIEW_SCHEDULER_TEST_SQLSERVER=Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true
dotnet test
```

Development uses SQLite (`interview-scheduler.dev.db`) and seeds two demo organisations. Instead of a bearer token, it signs you in from the `X-Org-Id` / `X-User-Id` headers. Try the requests in `Interview scheduler/Interview scheduler.http`.

## API

| Method | Route | Result |
|---|---|---|
| GET | `/api/candidates/{candidateId}/interviews` | 200 with the interviews in time order, each with its interviewer. 404 if the candidate is not in your organisation. |
| POST | `/api/candidates/{candidateId}/interviews` | Recruiters and hiring managers only. 201 when booked. 400 for invalid input, a past time, or an interviewer whose role is not Interviewer or HiringManager. 403 if you may not book. 404 for an unknown candidate. 409 if the interviewer or the candidate already has an overlapping interview. 422 if the `Idempotency-Key` was used for a different request. 429 over the organisation's rate limit, with `Retry-After`. |

POST body:

```json
{
  "interviewerId": "…",
  "scheduledAt": "2027-01-15T09:30:00Z",
  "durationMinutes": 45,
  "candidateEmail": "carl@example.com",
  "candidatePhone": "+447700900123"
}
```

- `scheduledAt` must end in `Z` or carry an offset. A time with no zone is refused rather than guessed.
- `durationMinutes` is optional, from 5 to 480, and defaults to 60.
- Interviews that touch end to start (10:00–11:00 then 11:00–12:00) do not count as overlapping.
- Each interview stores the candidate email and phone used for that booking. The candidate record only holds the latest.

**Retries.** Send an `Idempotency-Key` header: 1 to 255 printable ASCII characters, case-sensitive, scoped to your organisation.
- A repeat with the same key gets the first 201 response back, with `Idempotent-Replayed: true`, and nothing is booked again.
- The same key with a different request gets 422.
- Only successful bookings are remembered. A failed request has written nothing, so a retry of it is simply evaluated again.
- Keys are kept for 24 hours (`Idempotency:RetentionPeriod`). A retry after that is still refused, with 409, because it overlaps the booking it repeats.

## Design

**Tenant isolation, in three layers.**
1. `TenantContext(OrgId, UserId)` comes from the signed-in user's `org_id` and `sub` claims. A global EF Core query filter limits every tenant-owned entity to that organisation. With no tenant the filter matches nothing, so a missing tenant fails closed.
2. `SaveChanges` refuses to write a row of another organisation, or any tenant row when there is no tenant.
3. Foreign keys are composite `(OrgId, Id)`, so the database rejects an interview that points at another organisation's candidate or user.

Another organisation's candidate returns 404, not 403, so its existence is not revealed.

**Who may book.**
- Recruiters and hiring managers may book. Interviewers and hiring managers may be booked as interviewer. The rules live in `UserRoleRules`.
- An authorisation policy on the POST checks the role before the request body is read. The service checks it again on the same read it books with.
- Every role can list interviews.

The role is read from the **Users table, not the token**:
- The token is trusted for who the caller is (`sub`) and which organisation they act in (`org_id`). What they may do here is this service's own data.
- A role change takes effect on the next request, not when the token expires. A demoted recruiter can't keep booking for the token's lifetime.
- The identity provider doesn't need to know this service's roles.
- The interviewer's role has to come from the table anyway, because they are not the caller. One source for both rules.
- The cost is one indexed lookup per booking.

**Rate limiting.**
- Booking requests are limited per organisation with a token bucket: bursts of 20, and 60 a minute sustained (`RateLimiting:Booking`). Over the limit, the response is a 429 with `Retry-After`, and a warning is logged.
- The limit is keyed on the token's organisation, so one organisation cannot use up another's allowance.
- It runs after authentication and before authorisation, so a flood is turned away before the booking policy's database lookup.
- The limit is kept in memory **per instance**: with N instances an organisation gets N times the limit. A shared limit (for example in Redis) is the next step if that matters.

**Candidate contact details never go to the logs.**
- Logs carry ids only.
- `BookInterviewRequest`, `InterviewResponse` and `NewBooking` redact the email and phone in `ToString()`, because ASP.NET Core logs action arguments that way at Trace level.
- Booking retries log the exception type, not its message: database errors can echo the values being written.
- EF Core's sensitive-data logging is never turned on.
- `PiiLoggingTests` runs every booking path with all logging at Trace and fails if the email or phone appears anywhere. Keep it passing when adding logs.

**No double booking, even under concurrent requests.** Neither the interviewer nor the candidate can be in two overlapping interviews. Checking for an overlap and then inserting is not enough on its own. Two requests can both check, both find the slot free, and both insert. Every booking does three things:
1. Reads the interviewer's and the candidate's `ScheduleVersion`.
2. Checks for overlaps for both, in one query.
3. Saves the interview with both versions incremented, in the same transaction as the outbox messages and the idempotency record.

Each `ScheduleVersion` is an EF Core concurrency token, so the save runs `UPDATE … SET ScheduleVersion = v+1 WHERE Id = @id AND ScheduleVersion = v` for the user and for the candidate. If another booking for either of them committed after step 1, a version no longer matches and that update changes no rows. EF then throws, and the whole transaction rolls back, so nothing of the losing booking is saved. The loser starts again from fresh reads: it either finds a slot that still fits or returns 409.

This works on SQL Server at the default isolation level. A concurrent UPDATE of the same row waits for the first transaction to commit, then sees the new version. It also works on SQLite, which runs one writer at a time. Bookings for different interviewers never contend.

The tests force the worst case. An EF interceptor holds both requests until both have checked for overlaps, so neither has saved when the other checks. They run on SQLite and on SQL Server, for the same interviewer and for the same candidate with different interviewers. With either version increment removed, its test fails with both bookings saved.

A unique index on (OrgId, InterviewerId, ScheduledAtUtc) is a last line of defence against identical start times.

Two requests with the same `Idempotency-Key` are stopped the same way. The key is the primary key of the record saved with the booking, so the second commit fails, retries, and replays the first response.

**Transactional outbox for notifications.** The interview, the candidate's contact details and one email and one SMS message per hiring manager are saved in a single transaction. A hiring manager with no phone gets the email only; the skipped SMS is logged as a warning (event 2005) and counted in `booking.notification.skipped`. A background `OutboxProcessor` delivers them to `https://notify.internal/email` and `/sms`:
- An outage at the notify service never fails a booking.
- A booking is never saved without its notifications.
- Retries use exponential backoff with jitter; a message is dead-lettered after `Outbox:MaxAttempts` failures (`AttemptCount`, `LastError`).
- Several instances can run safely. A batch is claimed with a conditional UPDATE and a lease, so each message is held by one instance at a time.
- Delivery is at-least-once. The `Idempotency-Key` header (the outbox message id) lets the notify service drop a duplicate.

**Health probes.** Both are anonymous and return JSON with check names and statuses only, never exception details.
- `GET /health/live` (liveness) checks nothing outside the process. A database outage should not restart the pod, because a restart won't fix it.
- `GET /health/ready` (readiness) checks that the database is reachable, with a 5 s timeout. It returns 503 while the database is down, which takes the instance out of rotation. Set the probe's `timeoutSeconds` above 5.

**Outbox upkeep.**
- Each message's lease is renewed just before it is sent. A send that runs past its lease (`Outbox:LeaseDuration`) logs a warning (event 1006). If another instance has taken the message over, that is a separate warning (1005, possible duplicate), and the message is left to that instance. A message taken over before it is sent is skipped (1004), not sent twice.
- A cleanup job runs every `Outbox:CleanupInterval` and deletes delivered messages older than `Outbox:RetentionPeriod` (30 days), `CleanupBatchSize` rows at a time. Dead-lettered messages are never deleted automatically.

**Metrics** (meter `InterviewScheduler.Outbox`). They are exported over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, together with ASP.NET Core, HttpClient and runtime metrics.

| Instrument | Type | Suggested alert |
|---|---|---|
| `outbox.message.dead_lettered` | counter, tag `outbox.message.type` | any increase |
| `outbox.dead_lettered.messages` | gauge | > 0 |
| `outbox.pending.oldest_age` (s) | gauge: the outbox lag | > 5 min |
| `outbox.pending.messages` | gauge | sustained growth |
| `outbox.message.delivery_lag` (s) | histogram, booking → delivered | p95 |
| `outbox.lease.expired` | counter | any increase |
| `booking.notification.skipped` (meter `InterviewScheduler.Bookings`) | counter, tags `notification.channel`, `notification.skip_reason` (`no_phone`, `no_hiring_manager`) | any increase: a hiring manager's contact details need fixing |

The gauges are sampled every `Outbox:MetricsInterval`. They stop reporting if the sampler stops: alert on missing data too.

**Production configuration.** Use SQL Server with the migrations in `Persistence/Migrations` (`dotnet ef database update`) and JWT bearer authentication (`Authentication:JwtBearer:Authority` / `Audience`). The service refuses to start if the development header sign-in or the demo data is enabled outside Development.

## Changes to the given data model

- `Interview.InterviewId` is read as **`InterviewerId`**, the user running the interview. `CreatedAtUtc` was added.
- `User` gained **`Name`, `Email` and `Phone`**. The hiring manager has to be emailed and texted, and the interviewer has to be shown by name.
- `Interview` gained `DurationMinutes`, `EndsAtUtc` (stored so the overlap check runs in SQL), and `CandidateEmail` / `CandidatePhone` (the contact details used for that booking).
- `User` and `Candidate` gained `ScheduleVersion`, the concurrency tokens that serialise bookings for one interviewer and for one candidate. Migration `CandidateScheduleVersion` adds the candidate's.
- New `IdempotencyRecords` table: (OrgId, Key) primary key, request hash and stored response. Its key column uses a binary collation on SQL Server, so keys are case-sensitive.
- The migration `BookingIdempotencyDurationAndContactHistory` backfills existing interviews:
  - duration: 60 minutes
  - end time: computed from start and duration
  - contact details: the candidate's current details, the best available, since they were not recorded per booking before
- `OutboxMessage` gained **`AttemptCount`, `NextAttemptAtUtc`, `LockToken` and `LastError`** for retries and multi-instance delivery.

## Not done yet

- Interviews booked before this change may already overlap each other: the rule applies from now on.
- The rate limit is per instance, not shared across instances.
- Listing interviews is open to every role in the organisation.
- There are no endpoints to cancel or reschedule an interview.
- `Idempotency-Key` is optional. If every client should send one, it can be made required.
- Dead-lettered messages can now be alerted on but not replayed: there is no tool to re-queue them after a fix.
- The candidate's contact details are overwritten on each booking, with no history kept.
