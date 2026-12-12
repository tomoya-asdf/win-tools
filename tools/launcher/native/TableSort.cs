using System.Collections;
using System.Globalization;

namespace WinTools;

sealed class TableSort(ListView list, Func<ListViewItem, int, IComparable?>? key = null) : IComparer
{
    int column = -1;
    bool descending;
    string[]? captions;

    internal void SetCaption(int index,string caption)
    {
        captions ??= list.Columns.Cast<ColumnHeader>().Select(c=>c.Text).ToArray();
        captions[index]=caption;
        list.Columns[index].Text=caption+(index==column?descending?" ▼":" ▲":"");
    }
    internal void Enable() => list.ColumnClick += (_, e) => Toggle(e.Column);
    internal void Toggle(int index) => Set(index, column == index && !descending);
    internal void Set(int index, bool reverse, bool local = true)
    {
        column = index;
        descending = reverse;
        captions ??= list.Columns.Cast<ColumnHeader>().Select(c => c.Text).ToArray();
        for (int i = 0; i < captions.Length; i++)
            list.Columns[i].Text = captions[i] + (i == column ? descending ? " ▼" : " ▲" : "");
        list.ListViewItemSorter = local ? this : null;
        if (local) list.Sort();
    }

    public int Compare(object? x, object? y)
    {
        if (x is not ListViewItem a || y is not ListViewItem b || column < 0) return 0;
        return descending ? CompareRows(b, a) : CompareRows(a, b);
    }

    int CompareRows(ListViewItem a, ListViewItem b)
    {
        var left = key?.Invoke(a, column);
        var right = key?.Invoke(b, column);
        if (left != null && right != null && left.GetType() == right.GetType()) return left.CompareTo(right);
        if (left != null) return 1;
        if (right != null) return -1;
        return StringComparer.CurrentCultureIgnoreCase.Compare(a.SubItems[column].Text, b.SubItems[column].Text);
    }

    internal static DateTimeOffset? Timestamp(string text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var value) ? value : null;
    internal static long? Number(string text) =>
        long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
}
