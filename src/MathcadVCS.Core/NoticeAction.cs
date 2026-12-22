namespace MathcadVCS.Core;

public enum NoticeActionKind { History, OpenCopy, OpenFolder, OpenLog }

/// <summary>
/// What clicking a notification or one of its buttons does. Windows keeps notifications after the app has exited, and
/// starts it again when one is clicked, so this is stored in the notification as text.
/// </summary>
/// <param name="File">The worksheet's <see cref="TrackedFile.Key"/>, if it is about one.</param>
/// <param name="Version">The version's id, for <see cref="NoticeActionKind.OpenCopy"/>.</param>
public sealed record NoticeAction(NoticeActionKind Kind, string? File = null, string? Version = null)
{
    public static readonly NoticeAction History = new(NoticeActionKind.History);

    public static NoticeAction HistoryOf(TrackedFile? file) => new(NoticeActionKind.History, file?.Key);

    public static NoticeAction OpenCopy(TrackedFile file, VersionEntry version) => new(NoticeActionKind.OpenCopy, file.Key, version.Id);

    public IReadOnlyDictionary<string, string> Arguments
    {
        get
        {
            var arguments = new Dictionary<string, string> { ["action"] = Kind.ToString() };
            if (File is not null) arguments["file"] = File;
            if (Version is not null) arguments["version"] = Version;
            return arguments;
        }
    }

    /// <summary>Reads the arguments back; ones from another version of the app that make no sense here open the history.</summary>
    public static NoticeAction From(IEnumerable<KeyValuePair<string, string>> arguments)
    {
        var a = arguments.ToDictionary(p => p.Key, p => p.Value);
        var known = Enum.TryParse<NoticeActionKind>(a.GetValueOrDefault("action"), out var kind) && Enum.IsDefined(kind);
        return new(known ? kind : NoticeActionKind.History, a.GetValueOrDefault("file"), a.GetValueOrDefault("version"));
    }
}
