namespace SynthRiderzManager.Core.Models
{
    public readonly record struct SynthDbUpdateResult(
        int Inserted,
        int Updated,
        int TimestampsUpdated,
        bool Success);
}
