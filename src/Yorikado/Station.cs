using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using Yorikado.Core;

namespace Yorikado;

partial class Shell
{
    readonly StationGuestClient? station;
    readonly StationLaunchList? stationLaunchers;
    bool confirmingLaunch;
    readonly CancellationTokenSource stationLifetime = new();
    TextBlock? stationStatus, stationDeadline, stationError;
    TextBox? stationInput;
    Button? stationSubmit;
    Border? stationDot;
    Guid? displayedVisit;
    bool readingStation, sendingCode, attemptedStation;

    void ResetStationControls()
    {
        stationStatus = stationDeadline = stationError = null;
        stationInput = null;
        stationSubmit = null;
    }

    void AddStationDock(Grid inner)
    {
        AutomationProperties.SetAutomationId(clockText!, "station.remaining");
        Put(inner, Txt(T("station.deadline"), 16, false, Muted), 278, 13);
        stationDeadline = Txt("", 24, true);
        AutomationProperties.SetAutomationId(stationDeadline, "station.deadline");
        Typography.SetNumeralAlignment(stationDeadline, FontNumeralAlignment.Tabular);
        Put(inner, stationDeadline, 278, 33);
        stationStatus = Txt("", 19, true);
        AutomationProperties.SetLiveSetting(stationStatus, AutomationLiveSetting.Polite);
        Put(inner, stationStatus, 475, 28);
        Put(inner, VolumeButton(), 1577, 17);
    }

    // Polls and the one guest command return on the WPF dispatcher. Never rebuild a
    // page for a clock tick: the input caret, keyboard focus and library survive sync.
    async void TickStation()
    {
        if (station == null || stationLifetime.IsCancellationRequested) return;
        PaintStation();
        if (readingStation || sendingCode || confirmingLaunch) return;
        readingStation = true;
        try
        {
            await station.RefreshAsync(stationLifetime.Token);
            if (!stationLifetime.IsCancellationRequested) ApplyStationState();
        }
        catch (OperationCanceledException) when (stationLifetime.IsCancellationRequested) { }
        finally { readingStation = false; }
    }

    async void SubmitStationCode()
    {
        if (station == null || sendingCode || !station.CanRedeem || stationInput == null) return;
        if (loginCode.Length != 6 || !loginCode.All(char.IsAsciiDigit))
        {
            if (stationError != null) stationError.Text = T("login.badCode");
            stationInput.Focus();
            return;
        }
        sendingCode = true;
        PaintStation();
        try
        {
            var accepted = await station.RedeemAsync(loginCode, stationLifetime.Token);
            if (stationLifetime.IsCancellationRequested) return;
            sendingCode = false;
            ApplyStationState();
            if (!accepted && station.CanRedeem && stationError != null)
            {
                stationInput?.Clear();
                stationError.Text = T("login.badCode");
                stationInput?.Focus();
            }
        }
        catch (OperationCanceledException) when (stationLifetime.IsCancellationRequested) { }
        finally { sendingCode = false; }
    }

    void ApplyStationState()
    {
        attemptedStation = true;
        if (station is not { IsFresh: true, State: { } state })
        {
            ClearStationCode();
            PaintStation();
            return;
        }

        // A new visit must never inherit this window's previous guest or entered code.
        if (displayedVisit != state.SessionId)
        {
            ClearStationCode();
            if (session.SignedIn) Logout();
            displayedVisit = state.SessionId;
        }
        if (state.Status == "active" && !session.SignedIn)
        {
            ClearStationCode();
            CloseModal();
            if (session.OpenStationGuest(station, T("station.guest")))
            {
                ResetLogin();
                page = Page.Home;
                Refresh(Page.Login);
            }
        }
        else if (state.Status != "active" && session.SignedIn) Logout();
        PaintStation();
    }

    void ClearStationCode()
    {
        loginCode = "";
        stationInput?.Clear();
        if (stationError != null) stationError.Text = "";
    }

    void PaintStation()
    {
        if (station == null || stationStatus == null) return;
        bool fresh = station.IsFresh;
        bool expired = fresh && station.State?.Status == "active" && station.RemainingSeconds == 0;
        bool usable = fresh && !expired;
        if (!usable && HasModal) CloseModal();
        pageSurface.IsEnabled = usable;
        modalLayer.IsEnabled = usable;

        string status = !fresh ? attemptedStation ? "offline" : "connecting"
            : expired ? "expired" : station.State!.Status;
        string id = usable ? "station." + status : "station.stale";
        if (AutomationProperties.GetAutomationId(stationStatus) != id)
            AutomationProperties.SetAutomationId(stationStatus, id);
        stationStatus.Text = status == "issued"
            ? string.Format(T("station.issued"), station.State!.Minutes)
            : T("station." + status);
        stationStatus.Foreground = B(!usable ? Danger : status == "free" ? Muted : White);
        if (stationDot != null) stationDot.Background = B(usable ? "#86D4A8" : Danger);

        if (page == Page.Login)
        {
            if (clockText != null) clockText.Text = DateTime.Now.ToString("HH:mm");
            bool ready = !sendingCode && station.CanRedeem;
            if (stationSubmit != null) stationSubmit.IsEnabled = ready;
            if (stationInput != null) stationInput.IsEnabled = ready;
        }
        else
        {
            if (clockText != null) clockText.Text = TimeText(station.RemainingSeconds);
            if (stationDeadline != null)
                stationDeadline.Text = station.State?.EndsAtUtc?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? "";
        }
    }

    void CloseStation()
    {
        stationLifetime.Cancel();
        station?.Dispose();
        stationLifetime.Dispose();
    }
}
