namespace IshonchDesktop.Update;

/// <summary>Yangilanish holatini ko'rsatadigan joy (bosh sahifa). UpdateCoordinator interfeys turini bilmaydi.</summary>
public interface IUpdateView
{
    event Action? CheckUpdatesClicked;
    event Action? InstallUpdateClicked;
    /// <summary>Yangilash paroli kiritildi (bo'sh — saqlanganini o'chirish).</summary>
    event Action<string>? UpdateTokenEntered;

    /// <summary>Parol saqlangani/o'chirilgani ko'rinishda yangilansin.</summary>
    void RefreshUpdateStatus();

    /// <summary>Yangi versiya haqida xabar (null — yashiradi).</summary>
    void ShowUpdateBanner(string? text);

    void SetCheckingUpdates(bool busy);
}
