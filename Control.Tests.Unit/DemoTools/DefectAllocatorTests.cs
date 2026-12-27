using FluentAssertions;
using Control.DemoTools.Planning;

namespace Control.Tests.Unit.DemoTools;

public class DefectAllocatorTests
{
    private static readonly Guid Task = Guid.NewGuid();

    private static DefectAllocator Allocator(int quantity, int defect) =>
        new(new Dictionary<Guid, TaskOutput> { [Task] = new(quantity, defect) });

    [Fact]
    public void Take_WholeOutputInReports_SumsToTaskDefect()
    {
        var allocator = Allocator(1000, 17);

        var parts = new[] { 333, 1, 333, 333 }.Select(q => allocator.Take(Task, q)).ToList();

        parts.Sum().Should().Be(17);
        parts.Should().OnlyContain(d => d >= 0);
    }

    [Fact]
    public void Take_PartOfOutput_LeavesRestOfDefect()
    {
        Allocator(1000, 20).Take(Task, 500).Should().Be(10);
    }

    [Fact]
    public void Take_UnknownTaskOrNoOutput_IsZero()
    {
        var allocator = Allocator(1000, 20);

        allocator.Take(Guid.NewGuid(), 500).Should().Be(0);
        allocator.Take(Task, 0).Should().Be(0);
    }

    [Fact]
    public void Take_LargeQuantities_DoNotOverflow()
    {
        Allocator(2_000_000, 40_000).Take(Task, 2_000_000).Should().Be(40_000);
    }
}
