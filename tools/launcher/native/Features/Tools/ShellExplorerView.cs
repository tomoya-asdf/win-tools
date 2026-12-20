using System.Runtime.InteropServices;

namespace WinTools;

[ComVisible(true),Guid("361BBDC7-E6EE-4E13-BE58-58E2240C810F"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWinToolsExplorerBrowserEvents
{
    [PreserveSig] int OnNavigationPending(nint pidl);
    [PreserveSig] int OnViewCreated(nint shellView);
    [PreserveSig] int OnNavigationComplete(nint pidl);
    [PreserveSig] int OnNavigationFailed(nint pidl);
}

// ExplorerBrowser asks its site for the standard shell pane visibility service.
[ComVisible(true),Guid("6D5140C1-7436-11CE-8034-00AA006009FA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWinToolsShellServiceProvider
{
    [PreserveSig] int QueryService(ref Guid service,ref Guid iid,out nint result);
}
[ComVisible(true),Guid("E07010EC-BC17-44C0-97B0-46C7C95B9EDC"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IWinToolsExplorerPaneVisibility
{
    [PreserveSig] int GetPaneState(ref Guid pane,out uint state);
}
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
sealed class ExplorerPaneSite : IWinToolsShellServiceProvider,IWinToolsExplorerPaneVisibility
{
    static readonly Guid Visibility=typeof(IWinToolsExplorerPaneVisibility).GUID;
    static readonly Guid Navigation=new("CB316B22-25F7-42B8-8A09-540D23A43C2F");
    public int QueryService(ref Guid service,ref Guid iid,out nint result)
    {
        result=0;
        if(service!=Visibility)return unchecked((int)0x80004002); // E_NOINTERFACE
        nint unknown=Marshal.GetIUnknownForObject(this);
        try{return Marshal.QueryInterface(unknown,ref iid,out result);}
        finally{Marshal.Release(unknown);}
    }
    public int GetPaneState(ref Guid pane,out uint state)
    {
        // EPS_FORCE | EPS_DEFAULT_ON/OFF: show the real Shell navigation tree only.
        state=0x20000u|(pane==Navigation?1u:2u);return 0;
    }
}

// The actual Windows Shell folder view, hosted through Microsoft's ExplorerBrowser API.
// Each view keeps the Shell context menus, drag/drop, icons, columns and file operations.
sealed class ShellExplorerView : Panel, IMessageFilter
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct FolderSettings { public uint ViewMode, Flags; }
    [StructLayout(LayoutKind.Sequential)] struct NativeMessage
    {
        public nint Window; public uint Message; public nint WParam,LParam; public uint Time; public int X,Y; public uint Private;
    }
    [ComImport,Guid("FC4801A3-2BA9-11CF-A229-00AA003D7352"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectWithSite
    {
        [PreserveSig] int SetSite([MarshalAs(UnmanagedType.IUnknown)] object? site);
        [PreserveSig] int GetSite(ref Guid iid,out nint site);
    }
    [ComImport,Guid("DFD3B6B5-C10C-4BE9-85F6-A66969F402F6"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IExplorerBrowser
    {
        [PreserveSig] int Initialize(nint parent,ref Rect bounds,ref FolderSettings settings);
        [PreserveSig] int Destroy();
        [PreserveSig] int SetRect(nint deferred,Rect bounds);
        [PreserveSig] int SetPropertyBag([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int SetEmptyText([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int SetFolderSettings(ref FolderSettings settings);
        [PreserveSig] int Advise([MarshalAs(UnmanagedType.Interface)] IWinToolsExplorerBrowserEvents events,out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOptions(uint options);
        [PreserveSig] int GetOptions(out uint options);
        [PreserveSig] int BrowseToIDList(nint pidl,uint flags);
        [PreserveSig] int BrowseToObject(nint unknown,uint flags);
        [PreserveSig] int FillFromObject(nint unknown,int flags);
        [PreserveSig] int RemoveAll();
        [PreserveSig] int GetCurrentView(in Guid iid,out nint result);
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    sealed class BrowserEvents(ShellExplorerView view) : IWinToolsExplorerBrowserEvents
    {
        public int OnNavigationPending(nint pidl)=>0;
        public int OnViewCreated(nint shellView)=>0;
        public int OnNavigationComplete(nint pidl)
        {
            try { view.Completed(pidl); } catch(Exception e){view.Report(e.Message);}
            return 0;
        }
        public int OnNavigationFailed(nint pidl){view.Report("フォルダーを開けませんでした。");return 0;}
    }
    [ComImport,Guid("000214E3-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellView
    {
        [PreserveSig] int GetWindow(out nint window);
        [PreserveSig] int ContextSensitiveHelp(bool enter);
        [PreserveSig] int TranslateAccelerator(ref NativeMessage message);
        [PreserveSig] int EnableModeless(bool enabled);
        [PreserveSig] int UIActivate(uint state);
        [PreserveSig] int Refresh();
    }
    [ComImport,Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint mode);
        [PreserveSig] int SetCurrentViewMode(uint mode);
        [PreserveSig] int GetFolder(in Guid iid,out nint folder);
        [PreserveSig] int Item(int index,out nint pidl);
        [PreserveSig] int ItemCount(uint flags,out int count);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)] static extern int SHParseDisplayName(string name,nint bind,out nint pidl,uint attributes,out uint actual);
    [DllImport("shell32.dll")] static extern int SHGetNameFromIDList(nint pidl,uint kind,out nint name);
    [DllImport("user32.dll")] static extern bool IsChild(nint parent,nint child);
    [DllImport("user32.dll")] static extern nint SetFocus(nint window);
    [DllImport("user32.dll")] static extern int GetMessageTime();
    [DllImport("user32.dll")] static extern uint GetMessagePos();
    internal const string ThisPc = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
    internal const uint Back=0x4000, Forward=0x8000, ParentFolder=0x2000;
    internal static string SearchPath(string scope, string query) =>
        "search-ms:query=" + Uri.EscapeDataString(query.Trim()) + "&crumb=location:" + Uri.EscapeDataString(scope);
    internal static bool IsSearch(string path) => path.StartsWith("search-ms:", StringComparison.OrdinalIgnoreCase);
    internal static string? SearchArgument(string path, string key)
    {
        if(!IsSearch(path))return null;
        foreach(string parameter in path["search-ms:".Length..].Split('&'))
        {
            int equal=parameter.IndexOf('=');
            if(equal<0)continue;
            string value=Uri.UnescapeDataString(parameter[(equal+1)..]);
            if(key=="scope"&&parameter[..equal].Equals("crumb",StringComparison.OrdinalIgnoreCase)&&value.StartsWith("location:",StringComparison.OrdinalIgnoreCase))
                return value["location:".Length..];
            if(parameter[..equal].Equals(key,StringComparison.OrdinalIgnoreCase))return value;
        }
        return null;
    }
    readonly string bag;
    readonly bool showTree;
    IExplorerBrowser? browser;
    BrowserEvents? events;
    ExplorerPaneSite? paneSite;
    uint cookie;
    bool initialized, filtering, destroying, navigationPending, restoreMode=true;
    string? pendingSearch;
    readonly Dictionary<string,string> searchLocations=new(StringComparer.OrdinalIgnoreCase);
    uint mode;
    internal string LocationPath {get;private set;}
    internal string DisplayName {get;private set;}
    internal event Action? Navigated;
    internal event Action? Activated;
    internal event Action<string>? Error;
    internal Func<Keys,bool>? Shortcut;

    internal ShellExplorerView(string path,uint mode,string bag,bool showTree=false)
    {
        LocationPath=path;DisplayName=path;this.mode=mode;this.bag=bag;this.showTree=showTree;Dock=DockStyle.Fill;
    }
    Rect BoundsRect()=>new(){Right=ClientSize.Width,Bottom=ClientSize.Height};
    protected override void OnHandleCreated(EventArgs e){base.OnHandleCreated(e);EnsureBrowser();}
    protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);if(Visible&&IsHandleCreated)EnsureBrowser();}
    protected override void OnResize(EventArgs e){base.OnResize(e);if(initialized&&browser!=null)browser.SetRect(0,BoundsRect());}
    void EnsureBrowser()
    {
        if(browser!=null||destroying||IsDisposed||!Visible||!IsHandleCreated)return;
        try
        {
            browser=(IExplorerBrowser)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("71F96385-DDD6-48D3-A0C1-AE06E8B055FB"),true)!)!;
            if(showTree&&browser is IObjectWithSite site)
            {
                paneSite=new ExplorerPaneSite();
                int hr=site.SetSite(paneSite);
                if(hr<0){System.Diagnostics.Trace.WriteLine($"Explorer pane site: 0x{hr:X8}");paneSite=null;}
            }
            var bounds=BoundsRect();var settings=new FolderSettings{ViewMode=mode,Flags=0};
            Marshal.ThrowExceptionForHR(browser.Initialize(Handle,ref bounds,ref settings));initialized=true;
            Marshal.ThrowExceptionForHR(browser.SetPropertyBag(bag));
            Marshal.ThrowExceptionForHR(browser.SetOptions(showTree?2u:0u)); // EBO_SHOWFRAMES
            events=new BrowserEvents(this);Marshal.ThrowExceptionForHR(browser.Advise(events,out cookie));
            Application.AddMessageFilter(this);filtering=true;
            Navigate(LocationPath);
        }
        catch(Exception e){ReleaseBrowser();Report(e.Message);}
    }
    internal bool IsNavigating=>navigationPending;
    internal void Navigate(string path)
    {
        path=path.Trim().Trim('"');
        if(!IsSearch(path))path=Environment.ExpandEnvironmentVariables(path);
        if(path.Length==0)return;
        if(browser==null){LocationPath=path;EnsureBrowser();return;}
        nint pidl=0;
        try
        {
            if(IsSearch(path))
            {
                string scope=SearchArgument(path,"scope")??throw new ArgumentException("検索対象のフォルダーがありません。");
                string query=SearchArgument(path,"query")??throw new ArgumentException("検索条件がありません。");
                pidl=ShellFolderSearch.Create(scope,query);
            }
            else Marshal.ThrowExceptionForHR(SHParseDisplayName(path,0,out pidl,0,out _));
            pendingSearch=IsSearch(path)?path:null;
            navigationPending=true;Marshal.ThrowExceptionForHR(browser.BrowseToIDList(pidl,0));
        }
        catch(Exception e){navigationPending=false;Report(e.Message);}
        finally{if(pidl!=0)Marshal.FreeCoTaskMem(pidl);}
    }
    internal void Navigate(uint flags)
    {
        try{if(browser!=null){pendingSearch=null;navigationPending=true;Marshal.ThrowExceptionForHR(browser.BrowseToIDList(0,flags));}}
        catch(Exception e){navigationPending=false;Report(e.Message);}
    }
    static string? ItemName(nint pidl,uint type)
    {
        if(SHGetNameFromIDList(pidl,type,out var value)<0||value==0)return null;
        try{return Marshal.PtrToStringUni(value);}
        finally{Marshal.FreeCoTaskMem(value);}
    }
    void Completed(nint pidl)
    {
        if(destroying||IsDisposed)return;
        navigationPending=false;
        string location=ItemName(pidl,0x80058000)??ItemName(pidl,0x80028000)??LocationPath;
        if(pendingSearch is { } requested)searchLocations[location]=requested;
        pendingSearch=null;
        LocationPath=searchLocations.GetValueOrDefault(location,location);
        DisplayName=ItemName(pidl,0)??LocationPath;
        if(restoreMode){restoreMode=false;SetViewMode(mode);}
        mode=ViewMode;Navigated?.Invoke();
    }
    void Report(string message){navigationPending=false;pendingSearch=null;if(!destroying&&!IsDisposed)Error?.Invoke(message);}
    T? WithView<TInterface,T>(Func<TInterface,T> action) where TInterface:class
    {
        if(browser==null||!initialized||navigationPending)return default;
        if(browser.GetCurrentView(typeof(TInterface).GUID,out var pointer)<0||pointer==0)return default;
        try
        {
            var view=Marshal.GetObjectForIUnknown(pointer);
            try{return view is TInterface typed?action(typed):default;}
            finally{Marshal.ReleaseComObject(view);}
        }
        finally{Marshal.Release(pointer);}
    }
    internal uint ViewMode {get{uint current=WithView<IFolderView,uint>(v=>v.GetCurrentViewMode(out uint value)>=0?value:mode);return current>0?current:mode;}}
    internal int ItemCount=>WithView<IFolderView,int>(v=>v.ItemCount(2,out int count)>=0?count:0);
    internal void SetViewMode(uint value)
    {
        mode=value;
        try{WithView<IFolderView,int>(v=>{Marshal.ThrowExceptionForHR(v.SetCurrentViewMode(value));return 0;});}
        catch(Exception e){Report(e.Message);}
    }
    internal void RefreshFolder()=>WithView<IShellView,int>(v=>v.Refresh());
    internal void FocusFolder(){WithView<IShellView,int>(v=>{if(v.GetWindow(out nint hwnd)>=0){v.UIActivate(2);SetFocus(hwnd);}return 0;});}
    public bool PreFilterMessage(ref Message message)
    {
        if(!IsHandleCreated||!Visible||browser==null||!IsChild(Handle,message.HWnd))return false;
        if(message.Msg is 0x201 or 0x204 or 0x207){Activated?.Invoke();return false;}
        if(message.Msg is not (0x100 or 0x104))return false;
        Activated?.Invoke();
        Keys key=(Keys)(int)message.WParam|ModifierKeys;
        if(Shortcut?.Invoke(key)==true)return true;
        uint pos=GetMessagePos();
        var native=new NativeMessage{Window=message.HWnd,Message=(uint)message.Msg,WParam=message.WParam,LParam=message.LParam,Time=(uint)GetMessageTime(),X=(short)(pos&0xffff),Y=(short)(pos>>16)};
        try{return WithView<IShellView,bool>(v=>v.TranslateAccelerator(ref native)==0);}
        catch(COMException){return false;}
    }
    void ReleaseBrowser()
    {
        destroying=true;
        if(filtering){Application.RemoveMessageFilter(this);filtering=false;}
        if(browser!=null)
        {
            if(cookie!=0)browser.Unadvise(cookie);
            if(initialized)browser.Destroy();
            if(paneSite!=null&&browser is IObjectWithSite site)site.SetSite(null);
            paneSite=null;
            Marshal.ReleaseComObject(browser);browser=null;
        }
        cookie=0;initialized=false;events=null;destroying=false;restoreMode=true;navigationPending=false;
    }
    protected override void OnHandleDestroyed(EventArgs e){ReleaseBrowser();base.OnHandleDestroyed(e);}
    protected override void Dispose(bool disposing){if(disposing)ReleaseBrowser();base.Dispose(disposing);}
}
