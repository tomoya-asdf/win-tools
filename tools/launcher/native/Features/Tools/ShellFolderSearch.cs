using System.Globalization;
using System.Runtime.InteropServices;

namespace WinTools;

// Creates a native Shell search folder so the results have the same file operations as other ExplorerBrowser views.
static class ShellFolderSearch
{
    [ComImport, Guid("A879E3C4-AF77-44FB-8F37-EBD1487CF920"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IQueryParserManager
    {
        [PreserveSig] int CreateLoadedParser([MarshalAs(UnmanagedType.LPWStr)] string catalog, ushort language, in Guid iid, out nint parser);
        [PreserveSig] int InitializeOptions([MarshalAs(UnmanagedType.Bool)] bool naturalQuery, [MarshalAs(UnmanagedType.Bool)] bool autoWildcard, IQueryParser parser);
    }
    [ComImport, Guid("2EBDEE67-3505-43F8-9946-EA44ABC8E5B0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IQueryParser
    {
        [PreserveSig] int Parse([MarshalAs(UnmanagedType.LPWStr)] string query, nint customProperties, out IQuerySolution solution);
    }
    [ComImport, Guid("D6EBC66B-8921-4193-AFDD-A1789FB7FF57"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IQuerySolution
    {
        // IQuerySolution inherits the four IConditionFactory methods before GetQuery.
        [PreserveSig] int MakeNot(nint condition, [MarshalAs(UnmanagedType.Bool)] bool simplify, out nint result);
        [PreserveSig] int MakeAndOr(int type, nint conditions, [MarshalAs(UnmanagedType.Bool)] bool simplify, out nint result);
        [PreserveSig] int MakeLeaf(nint property, int operation, nint valueType, nint value, nint propertyTerm, nint operationTerm, nint valueTerm, [MarshalAs(UnmanagedType.Bool)] bool expand, out nint result);
        [PreserveSig] int Resolve(nint condition, uint options, ref SystemTime referenceTime, out nint result);
        [PreserveSig] int GetQuery(out nint condition, nint mainType);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct SystemTime
    {
        internal ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
        internal static SystemTime Now()
        {
            var now = DateTime.Now;
            return new SystemTime { Year=(ushort)now.Year, Month=(ushort)now.Month, DayOfWeek=(ushort)now.DayOfWeek,
                Day=(ushort)now.Day, Hour=(ushort)now.Hour, Minute=(ushort)now.Minute, Second=(ushort)now.Second, Milliseconds=(ushort)now.Millisecond };
        }
    }
    [ComImport, Guid("A0FFBC28-5482-4366-BE27-3E81E78E06C2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISearchFolderItemFactory
    {
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int SetFolderTypeID(Guid folderType);
        [PreserveSig] int SetFolderLogicalViewMode(int mode);
        [PreserveSig] int SetIconSize(int size);
        [PreserveSig] int SetVisibleColumns(uint count, nint columns);
        [PreserveSig] int SetSortColumns(uint count, nint columns);
        [PreserveSig] int SetGroupColumn(nint property);
        [PreserveSig] int SetStacks(uint count, nint properties);
        [PreserveSig] int SetScope(nint scope);
        [PreserveSig] int SetCondition(nint condition);
        [PreserveSig] int GetShellItem(in Guid iid, out nint item);
        [PreserveSig] int GetIDList(out nint pidl);
    }
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern int SHParseDisplayName(string name, nint bind, out nint pidl, uint attributes, out uint actual);
    [DllImport("shell32.dll")]
    static extern int SHCreateShellItemArrayFromIDLists(uint count, [In] nint[] pidls, out nint array);

    internal static nint Create(string scope, string query)
    {
        IQueryParserManager? manager = null;
        IQueryParser? parser = null;
        IQuerySolution? solution = null;
        ISearchFolderItemFactory? factory = null;
        nint parserPointer=0, condition=0, resolved=0, scopePidl=0, scopeArray=0;
        try
        {
            manager = (IQueryParserManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("5088B39A-29B4-4D9D-8245-4EE289222F66"), true)!)!;
            Marshal.ThrowExceptionForHR(manager.CreateLoadedParser("SystemIndex", (ushort)CultureInfo.CurrentUICulture.LCID, typeof(IQueryParser).GUID, out parserPointer));
            parser = (IQueryParser)Marshal.GetObjectForIUnknown(parserPointer);
            Marshal.ThrowExceptionForHR(manager.InitializeOptions(false, true, parser));
            Marshal.ThrowExceptionForHR(parser.Parse(query, 0, out solution));
            Marshal.ThrowExceptionForHR(solution.GetQuery(out condition, 0));
            var now = SystemTime.Now();
            Marshal.ThrowExceptionForHR(solution.Resolve(condition, 0, ref now, out resolved));
            Marshal.ThrowExceptionForHR(SHParseDisplayName(scope, 0, out scopePidl, 0, out _));
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists(1, [scopePidl], out scopeArray));
            factory = (ISearchFolderItemFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("14010E02-BBBD-41F0-88E3-EDA371216584"), true)!)!;
            Marshal.ThrowExceptionForHR(factory.SetDisplayName(query + " の検索結果"));
            Marshal.ThrowExceptionForHR(factory.SetScope(scopeArray));
            Marshal.ThrowExceptionForHR(factory.SetCondition(resolved));
            Marshal.ThrowExceptionForHR(factory.GetIDList(out nint result));
            return result;
        }
        finally
        {
            if (factory != null) Marshal.ReleaseComObject(factory);
            if (scopeArray != 0) Marshal.Release(scopeArray);
            if (scopePidl != 0) Marshal.FreeCoTaskMem(scopePidl);
            if (resolved != 0) Marshal.Release(resolved);
            if (condition != 0) Marshal.Release(condition);
            if (solution != null) Marshal.ReleaseComObject(solution);
            if (parser != null) Marshal.ReleaseComObject(parser);
            if (parserPointer != 0) Marshal.Release(parserPointer);
            if (manager != null) Marshal.ReleaseComObject(manager);
        }
    }
}
