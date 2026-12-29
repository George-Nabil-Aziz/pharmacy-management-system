namespace Pharmacy.Modules.Patients.Domain;

public static class NoteThreads
{
    public const int MaxLength = 2000;

    /// <summary>The original notes, newest first, each followed by its amendments and their amendments, oldest first.</summary>
    /// <param name="notes">Oldest first, so a note comes after the one it amends.</param>
    public static IReadOnlyList<T> InOrder<T>(IReadOnlyList<T> notes, Func<T, Guid> idOf, Func<T, Guid?> amends)
    {
        ArgumentNullException.ThrowIfNull(notes);
        ArgumentNullException.ThrowIfNull(idOf);
        ArgumentNullException.ThrowIfNull(amends);
        var threads = new List<List<T>>();
        var threadOf = new Dictionary<Guid, List<T>>();
        foreach (var note in notes)
        {
            if (amends(note) is not { } original || !threadOf.TryGetValue(original, out var thread))
            {
                threads.Add(thread = []);
            }

            thread.Add(note);
            threadOf[idOf(note)] = thread;
        }

        threads.Reverse();
        return [.. threads.SelectMany(t => t)];
    }
}
