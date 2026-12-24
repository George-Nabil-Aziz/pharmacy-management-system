using FluentAssertions;
using Pharmacy.Modules.Catalog.Domain;

namespace Pharmacy.Modules.Catalog.Tests;

public class CategoryTreeTests
{
    private static readonly Guid Pain = Guid.NewGuid(), Analgesics = Guid.NewGuid(), Combinations = Guid.NewGuid(), Cold = Guid.NewGuid(), Decongestants = Guid.NewGuid();

    private static readonly CategoryTree Tree = new(new Dictionary<Guid, Guid?>
    {
        [Pain] = null, [Analgesics] = Pain, [Combinations] = Analgesics, [Cold] = null, [Decongestants] = Cold,
    });

    [Fact] // US-03-02-AC1, AC2, TS-03-009
    public void Level_grows_with_depth_and_a_fourth_level_is_refused()
    {
        Tree.LevelUnder(null).Should().Be(1);
        Tree.LevelUnder(Pain).Should().Be(2);
        Tree.LevelUnder(Analgesics).Should().Be(3);
        Tree.CheckNew(Analgesics).Should().Be(CategoryPlacement.Valid);
        Tree.CheckNew(Combinations).Should().Be(CategoryPlacement.TooDeep);
    }

    [Fact] // US-03-02-AC3, TS-03-010: self, child and grandchild as the new parent
    public void A_category_cannot_move_under_itself_or_its_descendants()
    {
        Tree.CheckMove(Pain, Pain).Should().Be(CategoryPlacement.Cycle);
        Tree.CheckMove(Pain, Analgesics).Should().Be(CategoryPlacement.Cycle);
        Tree.CheckMove(Pain, Combinations).Should().Be(CategoryPlacement.Cycle);
    }

    [Fact] // US-03-02-AC3, TS-03-009: the whole subtree counts
    public void A_move_is_refused_when_the_subtree_would_be_too_deep()
    {
        Tree.CheckMove(Cold, Analgesics).Should().Be(CategoryPlacement.TooDeep);
        Tree.CheckMove(Cold, Pain).Should().Be(CategoryPlacement.Valid);
        Tree.CheckMove(Combinations, Decongestants).Should().Be(CategoryPlacement.Valid);
        Tree.CheckMove(Analgesics, null).Should().Be(CategoryPlacement.Valid);
        Tree.Subtree(Pain).Should().BeEquivalentTo([Pain, Analgesics, Combinations]);
    }
}
