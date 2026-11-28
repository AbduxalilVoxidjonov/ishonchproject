namespace IshonchDesktop.Update;

/// <summary>Yangilanish holatini ko'rsatadigan joy (bosh sahifa). UpdateCoordinator interfeys turini bilmaydi.</summary>
public interface IUpdateView
{
    event Action? CheckUpdatesClicked;
    event Action? InstallUpdateClicked;

    /// <summary>Yangi versiya haqida xabar (null — yashiradi).</summary>
    void ShowUpdateBanner(string? text);

    void SetCheckingUpdates(bool busy);
}
