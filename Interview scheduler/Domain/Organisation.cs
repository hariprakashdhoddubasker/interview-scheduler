namespace InterviewScheduler.Domain;

public sealed class Organisation(Guid id, string name)
{
    public Guid Id { get; private set; } = id;

    public string Name { get; private set; } = name;
}
