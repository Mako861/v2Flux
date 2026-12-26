namespace ServiceLib.V2Flux.Runtime;

internal static class CoreHealth
{
    internal record Status(ClientHealthState State, string Text, string Tooltip);

    internal static Status Evaluate(ConnectionSnapshot snapshot)
    {
        if (snapshot.HardGuardArmed)
        {
            return new(ClientHealthState.Error, "⛔ Проблема: сеть заблокирована Kill Switch",
                "Снимите Kill Switch переключателем в статус-баре или трее либо через меню v2Flux → «Снять Kill Switch сейчас» в главном окне.");
        }
        if (snapshot.GuardProblem)
        {
            return new(ClientHealthState.Warning, "⚠️ Проблема в Kill Switch", "Проверьте настройки Kill Switch.");
        }
        if (snapshot.Stage is ConnectionStage.Connecting or ConnectionStage.Switching or ConnectionStage.Disconnecting)
        {
            return new(ClientHealthState.Info, "ℹ️ Применяем изменения…", "Ожидаем завершения запуска или остановки VPN.");
        }
        if (!snapshot.DesiredTun && snapshot.LastError != "stop-failed")
        {
            return new(ClientHealthState.Info, "ℹ️ VPN выключен (TUN OFF)", "Включите TUN, чтобы использовать VPN.");
        }
        var errorStatus = snapshot.LastError switch
        {
            "tun-lost" => new Status(ClientHealthState.Error, "⛔ Ошибка: TUN потерян – трафик идёт DIRECT",
                "Адаптер TUN исчез. VPN остановлен, трафик идёт напрямую (DIRECT). Проверьте Wintun и перезапустите профиль."),
            "core-exit" => new Status(ClientHealthState.Error, "⛔ Ошибка: ядро остановилось – трафик идёт DIRECT",
                "Ядро неожиданно завершило работу. VPN остановлен, трафик идёт напрямую (DIRECT). Перезапустите профиль или выключите TUN."),
            "privileges-denied" => new Status(ClientHealthState.Warning, "⚠️ Нужны права администратора",
                "Недостаточно прав для запуска VPN. Проверьте права администратора."),
            "validation-failed" => new Status(ClientHealthState.Warning, "⚠️ Не удалось применить изменения",
                "Конфигурация не прошла проверку. Проверьте настройки профиля."),
            "missing-profile" => new Status(ClientHealthState.Warning, "⚠️ Не удалось применить изменения",
                "Профиль не найден. Выберите доступный профиль."),
            "stop-failed" => new Status(ClientHealthState.Warning, "⚠️ Не удалось применить изменения",
                "Не удалось остановить VPN. Проверьте журнал и повторите остановку."),
            _ => null
        };
        if (errorStatus != null)
        {
            return errorStatus;
        }
        if (!snapshot.PairAlive || !snapshot.UsesTun || string.IsNullOrWhiteSpace(snapshot.RunningProfileId)
            || string.IsNullOrWhiteSpace(snapshot.RequestedProfileId))
        {
            return new(ClientHealthState.Warning, "⚠️ TUN включён, но VPN не запущен",
                "Выберите и запустите профиль или выключите TUN.");
        }
        if (!snapshot.ActualTun)
        {
            return new(ClientHealthState.Warning, "⚠️ Ядра запущены, но TUN не поднялся",
                "Mihomo работает, но сетевой адаптер TUN не найден. Проверьте права администратора, Wintun и порты; при необходимости перезапустите профиль.");
        }
        if (snapshot.Managed && !snapshot.ControllerReady)
        {
            return new(ClientHealthState.Warning, "⚠️ Ядра запущены, но контроллер не готов",
                "Не удалось подтвердить готовность контроллера Mihomo. Проверьте конфигурацию и перезапустите профиль.");
        }
        if (snapshot.Managed && !snapshot.BridgeReady)
        {
            return new(ClientHealthState.Warning, "⚠️ Ядра запущены, но мост не готов",
                "Не удалось подтвердить готовность моста между ядрами. Проверьте журнал и перезапустите профиль.");
        }
        if (snapshot.RunningProfileId != snapshot.RequestedProfileId)
        {
            return new(ClientHealthState.Warning, "⚠️ Выбранный профиль ещё не применён",
                "VPN работает с прежней конфигурацией. Повторите активацию выбранного профиля.");
        }
        if (snapshot.LastError != null)
        {
            return new(ClientHealthState.Warning, "⚠️ Не удалось применить изменения", "Проверьте лог запуска и повторите применение профиля.");
        }
        return new(ClientHealthState.Success, "✅ TUN и ядра готовы",
            "Локальные ядра и TUN готовы. Доступность внешних сайтов проверяется отдельно через Speedtest или соединения.");
    }
}
