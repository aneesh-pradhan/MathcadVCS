using System.Runtime.InteropServices;

namespace MathcadVCS.App.Com;

// Mathcad 15's region interfaces are vtable interfaces derived from IDispatch but not marked dual, so they cannot
// be reached by late binding (`dynamic` or PowerShell). These declarations mirror automation.tlb: IIDs and member
// order were read from the type library. Each derived interface must redeclare its base members first.

internal enum MCRegionType
{
    Text = 0,
    Math = 1,
    Bitmap = 2,
    Metafile = 3,
    Ole = 4,
    Include = 5,
}

[ComImport, Guid("0f8c6002-ae35-11d1-b19d-0060971e663a"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IMathcadRegion
{
    object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    object Parent { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    MCRegionType Type { get; }
    string Tag { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int X { get; }
    int Y { get; }
}

[ComImport, Guid("d7162326-1fcf-476e-90aa-1520da995b6e"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IMathcadRegion2
{
    object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    object Parent { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    MCRegionType Type { get; }
    string Tag { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int X { get; }
    int Y { get; }
    object Metadata { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
    IMathInterface MathInterface { get; }
}

[ComImport, Guid("264912a6-6d0e-422f-8e3f-f741408b3417"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
internal interface IMathInterface
{
    string XML { [return: MarshalAs(UnmanagedType.BStr)] get; [param: MarshalAs(UnmanagedType.BStr)] set; }
    string UnitsXML { [return: MarshalAs(UnmanagedType.BStr)] get; }
    bool HasError { [return: MarshalAs(UnmanagedType.VariantBool)] get; }
    string ErrorMsg { [return: MarshalAs(UnmanagedType.BStr)] get; }
}

/// <summary>
/// Mathcad's private worksheet interface (automationprivate.tlb), used only for <see cref="IsModified"/>: unlike the public
/// NeedsSave, it can be set. The members before it only hold their places in the vtable and must not be called.
/// </summary>
[ComImport, Guid("f5d996d8-36ab-4337-9bfa-01e55574fcea"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IWorksheetPrivate
{
    void SetDocument_();
    void Fire_Changed_();
    void SetNodeComponentValue_();
    void SetHTMLExportPreferences_();
    void SetImageCache_();
    void GetHTMLStyles_();
    void SetWebScrollPos_();
    void SetSynchronous_();
    void GetInputs_();
    void GetOutputs_();
    void GetInputRegion_();
    void GetOutputRegion_();
    sbyte IsModified { get; set; } // reads as 0 or -1
}

/// <summary>Values of Mathcad's MCFileFormat enum used by Worksheet.SaveAs.</summary>
internal static class MCFileFormat
{
    public const int Xmcd = 20;  // mcXMCD (Mathcad 14/15 XML)
    public const int Xmcdz = 21; // mcXMCDZ (compressed)
}

internal static class MCSaveOption
{
    public const int SaveChanges = 0;
    public const int PromptToSaveChanges = 1;
    public const int DiscardChanges = 2;
}
