namespace BigFiles.Models;

public sealed class FileRow
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Folder { get; set; } = "";
    public long SizeBytes { get; set; }
    public string SizeText { get; set; } = "";
    public long UsedTicks { get; set; }
    public string UsedText { get; set; } = "";
    public string Level { get; set; } = "Yellow";   // Green | Yellow | Red
    public int LevelRank { get; set; }              // 0 Green, 1 Yellow, 2 Red (для сортировки)
    public string StatusText { get; set; } = "";
    public string Reason { get; set; } = "";        // коротко — в таблицу
    public string ReasonLong { get; set; } = "";    // подробно — в панель снизу и в подсказку
}
