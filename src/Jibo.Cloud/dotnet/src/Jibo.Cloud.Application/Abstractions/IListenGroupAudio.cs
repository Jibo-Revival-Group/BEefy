namespace Jibo.Cloud.Application.Abstractions;

public interface IListenGroupAudio
{
    /// <summary>
    /// Picks the clearest recording that at least <paramref name="minimum"/> recordings (itself included) share the
    /// speech of. Returns its index and the indexes of those recordings, or null when too few hold the same speech.
    /// </summary>
    (int Source, IReadOnlyList<int> Same)? Choose(IReadOnlyList<IReadOnlyList<byte[]>> recordings, int minimum);
}
