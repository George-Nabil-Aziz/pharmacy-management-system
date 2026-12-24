namespace Pharmacy.Modules.Catalog.Domain;

public enum CategoryPlacement
{
    Valid,
    TooDeep,
    Cycle,
}

/// <summary>Depth and cycle rules of the category forest (BR-03-013). <paramref name="parents"/> maps each category to its parent.</summary>
public sealed class CategoryTree(IReadOnlyDictionary<Guid, Guid?> parents)
{
    public const int MaxDepth = 3;

    /// <summary>Level of a category placed under the given parent (null = root, level 1).</summary>
    public int LevelUnder(Guid? parentId)
    {
        var level = 1;
        for (var current = parentId; current is not null; current = parents[current.Value])
        {
            level++;
        }

        return level;
    }

    /// <summary>The category and all its descendants.</summary>
    public IReadOnlySet<Guid> Subtree(Guid id)
    {
        var found = new HashSet<Guid> { id };
        while (true)
        {
            var children = parents.Where(p => p.Value is not null && found.Contains(p.Value.Value) && !found.Contains(p.Key)).Select(p => p.Key).ToList();
            if (children.Count == 0)
            {
                return found;
            }

            found.UnionWith(children);
        }
    }

    public CategoryPlacement CheckNew(Guid? parentId) => LevelUnder(parentId) > MaxDepth ? CategoryPlacement.TooDeep : CategoryPlacement.Valid;

    public CategoryPlacement CheckMove(Guid id, Guid? newParentId)
    {
        var subtree = Subtree(id);
        if (newParentId is not null && subtree.Contains(newParentId.Value))
        {
            return CategoryPlacement.Cycle;
        }

        var currentLevel = LevelUnder(parents[id]);
        var height = subtree.Max(c => LevelUnder(parents[c])) - currentLevel;
        return LevelUnder(newParentId) + height > MaxDepth ? CategoryPlacement.TooDeep : CategoryPlacement.Valid;
    }
}
