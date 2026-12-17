namespace ShowAndTell;

/// An app the copied image is pasted into, found by the start of its process name ("T3 Code (Beta)" is also T3 Code).
record SendTarget(string Title, string ProcessPrefix)
{
    public static readonly SendTarget T3Code = new("T3 Code", "T3 Code");
    public static readonly SendTarget Slack = new("Slack", "slack");
}
