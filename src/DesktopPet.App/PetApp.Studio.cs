using DesktopPet.App.Platform;
using DesktopPet.App.UI;
using DesktopPet.App.UI.Studio;

namespace DesktopPet.App;

/// <summary>寵物工作室（新增、編輯寵物）。</summary>
internal sealed partial class PetApp
{
    private PetStudio? _studio;

    public void ShowStudio(string? petId = null)
    {
        if (_studio is { IsDisposed: false })
        {
            if (petId != null) _studio.SelectPet(petId);
            if (_studio.WindowState == FormWindowState.Minimized) _studio.WindowState = FormWindowState.Normal;
            _studio.Activate();
            return;
        }
        var services = new StudioServices(
            GetLibrary: () => _library,
            ReloadLibrary: () => LoadLibrary(initial: false),
            IsBuiltIn: IsBuiltInPetFolder,
            UserPetsFolder: AppPaths.UserPets,
            AddToDesktop: id => AddPet(id),
            PetDeleted: RemovePetsWithId);
        try
        {
            var studio = new PetStudio(services, petId);
            studio.FormClosed += (_, _) => { if (_studio == studio) _studio = null; };
            _studio = studio;
            studio.Show();
            Native.SetForegroundWindow(studio.Handle);
        }
        catch (Exception ex)
        {
            Log.Error("開啟寵物工作室失敗", ex);
            ShowBalloon("寵物工作室打不開", ex.Message, ToolTipIcon.Error);
        }
    }

    private static bool IsBuiltInPetFolder(string dir)
    {
        try
        {
            var full = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar);
            var builtIn = Path.GetFullPath(AppPaths.BuiltInPets).TrimEnd(Path.DirectorySeparatorChar);
            return full.StartsWith(builtIn + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>寵物定義被刪掉了：桌面上的這種寵物也一起移除。</summary>
    private void RemovePetsWithId(string id)
    {
        foreach (var h in _pets.Where(h => h.Entry.Id == id).ToList()) RemovePet(h);
    }
}
