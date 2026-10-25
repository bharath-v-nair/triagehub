namespace TriageHub.BuildingBlocks.Platform;

/// <summary>Makes entity ids (ADR 0003: UUIDv7 made in .NET). Tests replace it, or the clock it reads, for predictable ids.</summary>
public interface IIdGenerator
{
    Guid NewId();
}

/// <summary>UUIDv7 stamped with the injected clock's time, so ids sort by creation time to the millisecond.</summary>
public sealed class UuidV7Generator(TimeProvider time) : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7(time.GetUtcNow());
}
