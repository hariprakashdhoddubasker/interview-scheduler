# Development prompts

This service was built with an AI coding agent. Below are the prompts I gave it, in order. After each step I reviewed the changes, ran the full test suite on SQLite and SQL Server, and decided the next step.
```

You are a senior .Net develper who can handle production level coding. I want you to create a small backend service in C# / .NET. 

Requirements
1. Several organisations use the service. Each has its own users, candidates and interviews. It should be separated with OrgID as Guid
2. A user can see a candidate's interviews: when each one is and who
   the interviewer is.
3. A user can book an interview for a candidate at a future time,
   recording the candidate's contact email and phone.
4. When an interview is booked, the organisation's hiring manager is
   notified by email and sms.

Given
- Email and SMS go through an internal HTTP service:
  https://notify.internal/email and https://notify.internal/sms.
  It will not resolve here; that is fine.
- Users are already signed in before they reach this service.

Data Model
Org - Id, Name
Users - Id, OrgId, Role
Cand - Id, OrgId, Name, Email,Phone
Interview - Id, OrgId, CandidateId, InterviewId, ScheduledAtUTC, CreatedByUserId
OutboxMessages - Id, OrgId, Type, ProcessedAtUTC, PayloadJson, CreatedAtUTC

Tentent context
record - GUID ORgID, UserId

EFCOre DB Set - Interview, Candidates,Outbox

API
Get - To get the list of interviews
Post - TO schedule the interview
```

Follow up prompts
1
```
The code works but I want you to make it production ready, dont rewrite the design as tenant isolation and outbox are fine. Start with this health check doesnt check db so add db check and split live/ready, outbox table never gets cleaned so add a cleanup job for sent msgs older than 30 days, also add metrics for dead lettered msgs and outbox lag, log a warning when lease expires mid send and add tests
```

2
```
NOw the booking side, add Idempotency-Key header on POST so if client retries it doesnt create 2 bookings, same key from same org should return the first response. Also add duration to interview, default 60 min and client can send it, and reject if it overlaps any booking the interviewer already has. This has to be safe when 2 requests come at the same time, not just a select before insert, and tell me how you made it safe. also store the candidate email and phone on the interview so we keep history of what was used for each booking, add a migration for the new columns and add tests for all of this especially the concurrent overlap one
```

3
```
Now security side, only recruiter and hiring manager can book and interviewer must have Interviewer or HiringManager role, tell me if you read the role from token or users table and why. Add rate limiting per org on POST. Make sure candidate email and phone never go into logs, check existing logs also. hiring manager without phone right now skips sms silently so log a warning and add a metric for it. Also stop same candidate being booked in 2 overlapping interviews, same concurrency safety as the interviewer check. tests for all
```

4
```
last one is deployment side. add opentelemetry tracing with a correlation id that flows from booking request into outbox message and onto the http call to notify, so if hiring manager says no sms came i can trace it end to end. Add a dockerfile, small and non root, and a docker-compose with api, a seperate worker (same image with Outbox:Enabled true and api only one with false) and sql server. migrations should run as a separate step in compose and pipeline not on app startup. in readme clearly write that we depend on notify.internal honouring Idempotency-Key and what happens if it doesnt. also ScheduleContended should return 503 with Retry-After not 409 so client knows to retry. dont add rabbitmq
```

5
```
Small fix in CI, the deploy job will fail on every push to main bcoz there is no MIGRATION_CONNECTION_STRING secret and github runners cant reach my server anyway so turn it off with if: vars.DEPLOY_ENABLED == 'true' so it only runs when i set that variable, and write in readme how to turn it on. Also add a .gitattributes so line endings are same everywhere, git keeps giving LF/CRLF warnings and add dependabot for nuget, docker and github actions, weekly. dont change anyting else
```