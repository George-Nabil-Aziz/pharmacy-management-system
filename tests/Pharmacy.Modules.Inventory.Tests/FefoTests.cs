using FluentAssertions;
using Pharmacy.Modules.Inventory.Domain;

namespace Pharmacy.Modules.Inventory.Tests;

public class FefoTests
{
    private static readonly DateOnly Today = new(2026, 11, 9);
    private static readonly Guid Medicine = Guid.NewGuid();
    private static readonly DateTimeOffset Morning = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    private static BatchStock Batch(int daysToExpiry, int onHand, int reserved = 0, bool quarantined = false, Guid? medicine = null, DateTimeOffset? createdAt = null, Guid? id = null)
        => new(new BatchFacts(id ?? Guid.NewGuid(), medicine ?? Medicine, "B", Today.AddDays(daysToExpiry), 1, null, quarantined, createdAt ?? Morning), onHand, reserved, 1);

    private static FefoResult Allocate(IReadOnlyList<BatchStock> batches, bool mayOverride, params FefoLine[] lines) => Fefo.Allocate(lines, batches, Today, Today.AddDays(30), mayOverride);

    private static FefoLine Line(int quantity, Guid? explicitBatch = null, Guid? medicine = null, string key = "L1") => new(key, medicine ?? Medicine, quantity, explicitBatch);

    private static IEnumerable<(Guid, int)> Picks(FefoResult result) => result.Lines.SelectMany(l => l.Picks).Select(p => (p.Batch.Facts.Id, p.Quantity));

    [Fact] // US-04-04-AC1, AC2, BR-04-009
    public void Batches_are_taken_by_expiry_then_arrival_then_id()
    {
        var x = Batch(80, 10, createdAt: Morning.AddHours(1), id: Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var y2 = Batch(80, 1, id: Guid.Parse("00000000-0000-0000-0000-000000000003"));
        var y1 = Batch(80, 2, id: Guid.Parse("00000000-0000-0000-0000-000000000002"));
        var z = Batch(50, 5);

        Picks(Allocate([x, y2, y1, z], false, Line(12))).Should().Equal((z.Facts.Id, 5), (y1.Facts.Id, 2), (y2.Facts.Id, 1), (x.Facts.Id, 4));
        Picks(Allocate([x, z], false, Line(5))).Should().Equal([(z.Facts.Id, 5)], "a batch that is not needed is not mentioned");
    }

    [Fact] // US-04-04-AC3 (CS-02)
    public void Only_sellable_stock_is_taken()
    {
        var v = Batch(31, 3);
        BatchStock[] batches = [Batch(0, 9), Batch(30, 9), Batch(200, 9, quarantined: true), Batch(100, 4, reserved: 4), v];

        Picks(Allocate(batches, true, Line(3))).Should().Equal((v.Facts.Id, 3));
        var refused = Allocate(batches, true, Line(4));
        refused.Shortages.Should().Equal(new FefoShortage("L1", Medicine, 4, 3));
        refused.Error!.Code.Should().Be("INVENTORY.INSUFFICIENT_STOCK");
    }

    [Fact] // US-04-04-AC5, AC8, TS-04-028
    public void Every_short_line_is_reported_and_lines_of_one_medicine_share_its_stock()
    {
        var other = Guid.NewGuid();
        var result = Allocate([Batch(50, 5), Batch(50, 2, medicine: other)], false, Line(3), Line(3, key: "L2"), Line(6, medicine: other, key: "L3"), Line(1, medicine: Guid.NewGuid(), key: "L4"));

        result.Shortages.Select(s => (s.LineKey, s.Requested, s.Sellable)).Should().Equal(("L2", 3, 2), ("L3", 6, 2), ("L4", 1, 0));
        result.Lines.Select(l => l.Line.Key).Should().Equal("L1");
    }

    [Fact] // US-04-05-AC1, AC2, AC3, TS-04-035
    public void Another_batch_than_the_first_needs_the_permission()
    {
        var (z, y) = (Batch(50, 5), Batch(80, 10));

        Allocate([y, z], true, Line(4, y.Facts.Id)).Lines.Single().Should().BeEquivalentTo(new { OverriddenBatchId = z.Facts.Id, Picks = new[] { new { Quantity = 4 } } });
        Allocate([y, z], false, Line(4, y.Facts.Id)).Error!.Code.Should().Be("INVENTORY.FEFO_OVERRIDE_NOT_PERMITTED");
        Allocate([y, z], false, Line(4, z.Facts.Id)).Lines.Single().OverriddenBatchId.Should().BeNull();
        Allocate([y, z], false, Line(5), Line(4, y.Facts.Id, key: "L2")).Error.Should().BeNull("the first line used up the batch that expires first");
    }

    [Fact] // US-04-05-AC4, AC5, AC6
    public void A_chosen_batch_must_be_sellable_and_cover_the_whole_line()
    {
        var other = Batch(80, 10, medicine: Guid.NewGuid());
        BatchStock[] batches = [Batch(0, 9), Batch(30, 9), Batch(200, 9, quarantined: true), other, Batch(80, 3), Batch(40, 50)];

        string? Reason(int batch) => Allocate(batches, true, Line(1, batches[batch].Facts.Id)).Error!.Extensions!["reason"] as string;
        new[] { Reason(0), Reason(1), Reason(2), Reason(3) }.Should().Equal("Expired", "DoNotSellWindow", "Quarantined", "WrongMedicine");
        Allocate(batches, true, Line(4, batches[4].Facts.Id)).Shortages.Single().Sellable.Should().Be(3, "the rest is not taken from another batch");
    }

    [Fact] // TS-04-021, SPEC-04 §18: random stock and carts
    public void Allocations_always_serve_the_whole_line_in_order_and_never_more_than_there_is()
    {
        var random = new Random(4);
        for (var run = 0; run < 2000; run++)
        {
            Guid[] medicines = [Guid.NewGuid(), Guid.NewGuid()];
            var batches = Enumerable.Range(0, random.Next(0, 9)).Select(_ =>
            {
                var onHand = random.Next(0, 8);
                return Batch(random.Next(-5, 60), onHand, random.Next(0, onHand + 1), random.Next(5) == 0, medicines[random.Next(2)], Morning.AddMinutes(random.Next(3)));
            }).ToList();
            var lines = Enumerable.Range(0, random.Next(1, 5)).Select(i => Line(random.Next(1, 12), medicine: medicines[random.Next(2)], key: $"L{i}")).ToArray();

            var result = Allocate(batches, false, lines);

            result.Lines.Select(l => l.Line.Key).Concat(result.Shortages.Select(s => s.LineKey)).Should().BeEquivalentTo(lines.Select(l => l.Key));
            result.Lines.All(l => l.Picks.Sum(p => p.Quantity) == l.Line.Quantity && l.Picks.All(p => p.Quantity > 0 && p.Batch.Facts.MedicineId == l.Line.MedicineId)).Should().BeTrue();
            var taken = result.Lines.SelectMany(l => l.Picks).GroupBy(p => p.Batch).ToDictionary(g => g.Key, g => g.Sum(p => p.Quantity));
            taken.All(t => t.Value <= t.Key.Available && t.Key.Facts.IneligibleReason(Today, Today.AddDays(30)) is null).Should().BeTrue();
            foreach (var last in taken.Keys.GroupBy(b => b.Facts.MedicineId).Select(g => g.MaxBy(b => (b.Facts.ExpiryDate, b.Facts.CreatedAt))!))
            {
                batches.Where(b => b.Facts.MedicineId == last.Facts.MedicineId && b.Facts.IneligibleReason(Today, Today.AddDays(30)) is null && b.Available > 0
                        && (b.Facts.ExpiryDate, b.Facts.CreatedAt).CompareTo((last.Facts.ExpiryDate, last.Facts.CreatedAt)) < 0)
                    .All(b => taken.GetValueOrDefault(b) == b.Available).Should().BeTrue("a later batch is used only when the earlier ones are empty");
            }
        }
    }
}
