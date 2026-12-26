using System.Runtime.InteropServices;
using System.Numerics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;

namespace PenumbraModPreview.Ipc;

/// <summary>
/// Penumbra's mod list draws each row through Im.Tree.Leaf, which reaches native igTreeNodeEx_Str.
/// Hooking that export lets us know the label of the row currently under the pointer without changing
/// Penumbra's own list. Only labels that match a real mod name are used by the coordinator.
/// </summary>
public sealed unsafe class ImGuiModRowProbe : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte TreeNodeExStrFn(byte* label, int flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte CheckboxFn(byte* label, byte* value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte RadioButtonBoolFn(byte* label, byte active);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte SelectableBoolFn(byte* label, byte selected, int flags, Vector2 size);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte SelectableBoolPtrFn(byte* label, byte* selected, int flags, Vector2 size);

    private readonly IPluginLog log;
    private IGameInteropProvider? interop;
    private Hook<TreeNodeExStrFn>? treeNodeHook;
    private Hook<CheckboxFn>? checkboxHook;
    private Hook<RadioButtonBoolFn>? radioButtonHook;
    private Hook<SelectableBoolFn>? selectableHook;
    private Hook<SelectableBoolPtrFn>? selectablePtrHook;
    private nint isItemHoveredAddress;
    private nint getWindowPosAddress;
    private nint getWindowSizeAddress;
    private string? lastLabel;
    private string? lastOptionLabel;
    private Vector2 lastWindowPos;
    private Vector2 lastWindowSize;
    private long lastHoverTickMs;
    private long lastOptionTickMs;
    private long lastWindowTickMs;

    public bool Available { get; private set; }

    public ImGuiModRowProbe(IGameInteropProvider gameInterop, IPluginLog log)
    {
        interop = gameInterop;
        this.log = log;
        Available = TryInstall();
        if (!Available) log.Warning("Could not install the Penumbra mod-row hover hook; mod list previews are disabled.");
    }

    /// <summary>Returns the most recent hovered tree-row label while it is still fresh.</summary>
    public string? TryGetHovered(TimeSpan maxAge)
    {
        if (lastLabel is null) return null;
        if (Environment.TickCount64 - lastHoverTickMs > (long)maxAge.TotalMilliseconds)
        {
            lastLabel = null;
            return null;
        }
        return lastLabel;
    }

    /// <summary>Returns the most recently hovered checkbox/radio label (Penumbra mod option).</summary>
    public bool TryGetHoveredOption(TimeSpan maxAge, out string? label, out Vector2 position, out Vector2 size)
    {
        label = null;
        position = lastWindowPos;
        size = lastWindowSize;
        if (lastOptionLabel is null) return false;
        if (Environment.TickCount64 - lastOptionTickMs > (long)maxAge.TotalMilliseconds) return false;
        label = lastOptionLabel;
        return true;
    }

    /// <summary>Returns the ImGui window rect that contained the most recently hovered row.</summary>
    public bool TryGetHoveredWindowRect(TimeSpan maxAge, out Vector2 position, out Vector2 size)
    {
        position = lastWindowPos;
        size = lastWindowSize;
        if (size.X <= 1f || size.Y <= 1f) return false;
        return Environment.TickCount64 - lastWindowTickMs <= (long)maxAge.TotalMilliseconds;
    }

    private bool TryInstall()
    {
        try
        {
            var module = GetModuleHandleW("cimgui.dll");
            if (module == 0 || interop is null) return false;
            isItemHoveredAddress = NativeLibrary.GetExport(module, "igIsItemHovered");
            var treeNodeAddress = NativeLibrary.GetExport(module, "igTreeNodeEx_Str");
            var checkboxAddress = NativeLibrary.GetExport(module, "igCheckbox");
            var radioButtonAddress = NativeLibrary.GetExport(module, "igRadioButton_Bool");
            var selectableAddress = NativeLibrary.GetExport(module, "igSelectable_Bool");
            var selectablePtrAddress = NativeLibrary.GetExport(module, "igSelectable_BoolPtr");
            getWindowPosAddress = NativeLibrary.GetExport(module, "igGetWindowPos");
            getWindowSizeAddress = NativeLibrary.GetExport(module, "igGetWindowSize");
            if (isItemHoveredAddress == 0 || treeNodeAddress == 0
                || getWindowPosAddress == 0 || getWindowSizeAddress == 0) return false;

            treeNodeHook = interop.HookFromAddress<TreeNodeExStrFn>(treeNodeAddress, TreeNodeExDetour);
            treeNodeHook.Enable();
            if (checkboxAddress != 0)
            {
                checkboxHook = interop.HookFromAddress<CheckboxFn>(checkboxAddress, CheckboxDetour);
                checkboxHook.Enable();
            }
            if (radioButtonAddress != 0)
            {
                radioButtonHook = interop.HookFromAddress<RadioButtonBoolFn>(radioButtonAddress, RadioButtonDetour);
                radioButtonHook.Enable();
            }
            if (selectableAddress != 0)
            {
                selectableHook = interop.HookFromAddress<SelectableBoolFn>(selectableAddress, SelectableDetour);
                selectableHook.Enable();
            }
            if (selectablePtrAddress != 0)
            {
                selectablePtrHook = interop.HookFromAddress<SelectableBoolPtrFn>(selectablePtrAddress, SelectablePtrDetour);
                selectablePtrHook.Enable();
            }
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not install the native ImGui tree-node hook.");
            Dispose();
            return false;
        }
    }

    private byte TreeNodeExDetour(byte* label, int flags)
    {
        var result = treeNodeHook!.Original(label, flags);
        if (label is not null && IsItemHovered())
        {
            var text = Marshal.PtrToStringUTF8((nint)label);
            if (!string.IsNullOrWhiteSpace(text))
            {
                lastLabel = CleanLabel(text);
                lastOptionLabel = null;
                lastWindowPos = ReadVec2(getWindowPosAddress);
                lastWindowSize = ReadVec2(getWindowSizeAddress);
                lastHoverTickMs = Environment.TickCount64;
                lastWindowTickMs = lastHoverTickMs;
            }
        }
        return result;
    }

    private byte CheckboxDetour(byte* label, byte* value)
    {
        var result = checkboxHook!.Original(label, value);
        RecordOptionHover(label);
        return result;
    }

    private byte RadioButtonDetour(byte* label, byte active)
    {
        var result = radioButtonHook!.Original(label, active);
        RecordOptionHover(label);
        return result;
    }

    private byte SelectableDetour(byte* label, byte selected, int flags, Vector2 size)
    {
        var result = selectableHook!.Original(label, selected, flags, size);
        RecordOptionHover(label);
        return result;
    }

    private byte SelectablePtrDetour(byte* label, byte* selected, int flags, Vector2 size)
    {
        var result = selectablePtrHook!.Original(label, selected, flags, size);
        RecordOptionHover(label);
        return result;
    }

    private void RecordOptionHover(byte* label)
    {
        if (label is null || !IsItemHovered()) return;
        var text = CleanLabel(Marshal.PtrToStringUTF8((nint)label) ?? "");
        if (string.IsNullOrWhiteSpace(text)) return;
        lastOptionLabel = text;
        lastLabel = null;
        lastWindowPos = ReadVec2(getWindowPosAddress);
        lastWindowSize = ReadVec2(getWindowSizeAddress);
        lastOptionTickMs = Environment.TickCount64;
        lastWindowTickMs = lastOptionTickMs;
    }

    private static string CleanLabel(string label)
    {
        var id = label.IndexOf("##", StringComparison.Ordinal);
        return (id >= 0 ? label[..id] : label).Trim();
    }

    private bool IsItemHovered()
        => ((delegate* unmanaged[Cdecl]<int, byte>)isItemHoveredAddress)(0) != 0;

    private static Vector2 ReadVec2(nint address)
    {
        Vector2 value;
        ((delegate* unmanaged[Cdecl]<Vector2*, void>)address)(&value);
        return value;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string moduleName);

    public void Dispose()
    {
        treeNodeHook?.Dispose();
        treeNodeHook = null;
        checkboxHook?.Dispose();
        checkboxHook = null;
        radioButtonHook?.Dispose();
        radioButtonHook = null;
        selectableHook?.Dispose();
        selectableHook = null;
        selectablePtrHook?.Dispose();
        selectablePtrHook = null;
        interop = null;
        Available = false;
    }
}
