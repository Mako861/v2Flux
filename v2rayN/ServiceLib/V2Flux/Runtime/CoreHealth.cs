#nullable enable
namespace ServiceLib.V2Flux.Runtime;

internal static class CoreHealth
{
    internal record Status(ClientHealthState State, string Text, string Tooltip);

    internal static Status Evaluate(ConnectionSnapshot snapshot)
    {
        if (snapshot.HardGuardArmed && snapshot.GuardProblem)
        {
            return new(ClientHealthState.Error, "⛔ Сеть заблокирована (Kill Switch)",
                "Нажмите «Снять KS» или выключите Kill Switch, чтобы вернуть сеть.");
        }
        if (snapshot.GuardProblem)
        {
            return new(ClientHealthState.Warning, "⚠️ Сбой Kill Switch",
                "Откройте настройки защиты или перезапустите VPN.");
        }
        if (snapshot.Stage is ConnectionStage.Connecting or ConnectionStage.Switching or ConnectionStage.Disconnecting)
        {
            return snapshot.HardGuardArmed
                ? new(ClientHealthState.Info, "ℹ️ Перезапуск TUN (Kill Switch)…",
                    "Kill Switch временно защищает сеть, пока перезапускается туннель.")
                : new(ClientHealthState.Info, "ℹ️ Применяем…",
                    "Обновляем состояние туннеля и ядер.");
        }
        if (snapshot.HardGuardArmed)
        {
            return new(ClientHealthState.Error, "⛔ Сеть заблокирована (Kill Switch)",
                "Нажмите «Снять KS» или выключите Kill Switch, чтобы вернуть сеть.");
        }
        if (!snapshot.DesiredTun && snapshot.LastError != "stop-failed")
        {
            return new(ClientHealthState.Info, "ℹ️ VPN выключен",
                "Трафик идёт напрямую. Нажмите кнопку ниже, чтобы подключиться.");
        }
        var errorStatus = snapshot.LastError switch
        {
            "tun-lost" => new Status(ClientHealthState.Error, "⛔ Туннель потерян – трафик напрямую",
                "Адаптер TUN отключился. Перезапустите профиль или проверьте драйвер Wintun."),
            "core-exit" => new Status(ClientHealthState.Error, "⛔ Ядро остановлено – трафик напрямую",
                "Ядро неожиданно завершило работу. Перезапустите профиль или выключите VPN."),
            "privileges-denied" => new Status(ClientHealthState.Warning, "⚠️ Нужны права администратора",
                "Недостаточно прав для запуска TUN. Запустите v2Flux от имени администратора."),
            "validation-failed" => new Status(ClientHealthState.Warning, "⚠️ Ошибка конфигурации",
                "Профиль не прошёл проверку. Проверьте его параметры."),
            "missing-profile" => new Status(ClientHealthState.Warning, "⚠️ Профиль не выбран",
                "Профиль не найден. Выберите сервер из списка слева."),
            "stop-failed" => new Status(ClientHealthState.Warning, "⚠️ Не удалось остановить VPN",
                "Не удалось остановить VPN. Повторите отключение или проверьте логи."),
            _ => null
        };
        if (errorStatus != null)
        {
            return errorStatus;
        }
        if (!snapshot.PairAlive || !snapshot.UsesTun || string.IsNullOrWhiteSpace(snapshot.RunningProfileId)
            || string.IsNullOrWhiteSpace(snapshot.RequestedProfileId))
        {
            return new(ClientHealthState.Warning, "⚠️ VPN не запущен",
                "Выберите профиль и нажмите кнопку подключения.");
        }
        if (!snapshot.ActualTun)
        {
            return new(ClientHealthState.Warning, "⚠️ Адаптер TUN не запущен",
                "Ядра работают, но адаптер TUN не поднялся. Проверьте права администратора и Wintun.");
        }
        if (snapshot.Managed && !snapshot.ControllerReady)
        {
            return new(ClientHealthState.Warning, "⚠️ Контроллер Mihomo не отвечает",
                "Перезапустите профиль или проверьте логи.");
        }
        if (snapshot.Managed && !snapshot.BridgeReady)
        {
            return new(ClientHealthState.Warning, "⚠️ Мост ядер не готов",
                "Перезапустите профиль или проверьте логи.");
        }
        if (snapshot.RunningProfileId != snapshot.RequestedProfileId)
        {
            return new(ClientHealthState.Warning, "⚠️ Профиль не применён",
                "Активен прежний сервер. Нажмите на нужный профиль ещё раз.");
        }
        if (snapshot.LastError != null)
        {
            return new(ClientHealthState.Warning, "⚠️ Не удалось применить изменения",
                "Проверьте логи запуска и повторите подключение.");
        }
        return new(ClientHealthState.Success, "✅ VPN подключён",
            "Туннель и ядра активны. Для проверки канала нажмите «Проверить пинг».");
    }
}
