#include "WiFi.h"
#include "WiFiUdp.h"
#include <ArduinoJson.h>
#include <LittleFS.h>

#include "ISounds.h"
#include "statemachine/SystemStates.h"
#include "statemachine/AwaitingStartState.h"
#include "graphics/DisplayManager.h"
#include "graphics/DisplayBackgroundCommand.h"
#include "statemachine/Services.h"
#include "widgets/WiFiStatusWidget.h"
#include "widgets/UIWidgetIds.h"
#include "graphics/AddWidgetCommand.h"
#include "graphics/RemoveWidgetCommand.h"
#include "graphics/SetTextureCommand.h"
#include "graphics/SetTextCommand.h"
#include "widgets/TextureWidget.h"
#include "TeamIDs.h"
#include "widgets/TextWidget.h"
#include "SystemTime.h"
#include <SimpleFTPServer.h>
#include "GamePlan.h"

AwaitingStartState::AwaitingStartState(CombatLRServices& services)
    : _services(services),
      _connectionShown(false),
      _network(services.systemConfig, services.gamePlan.GetVersion(), services.gamePlan.GetProjectName()),
      _exitPacer(false),
      _networkShudown(false)
{
    _exitPacer.SetPace(1000);
}

void AwaitingStartState::EntryCommon()
{
    _services.displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new DisplayBackgroundCommand("/logo.bmp")));

    WidgetPosition posWifi(320-32,0);
    WiFiStatusWidget* statusWidget = new WiFiStatusWidget(
        UIWidgetIds::WiFiStatus,
        _services.displayManager.GetTextureManager(),posWifi);
    _services.displayManager.Send(std::make_unique<AddWidgetCommand>(statusWidget));

    WidgetPosition textPos={TextX,TextY};
    TextWidget* textWidget = new TextWidget(
        UIWidgetIds::IPAdrString, "xx.xx.xx.xx", textPos,
        TextFont,MC_DATUM,TFT_WHITE,TFT_BLACK,TextZoom);
    _services.displayManager.Send(
        std::unique_ptr<IDisplayCommand>(new AddWidgetCommand(textWidget)));

    WidgetPosition ssidTextPos={TextX, TextY+20};
    textWidget = new TextWidget(
        UIWidgetIds::SSIDString, "", ssidTextPos,
        TextFont,MC_DATUM,TFT_WHITE,TFT_BLACK,1);
    _services.displayManager.Send(
        std::unique_ptr<IDisplayCommand>(new AddWidgetCommand(textWidget)));

    WiFi.mode(WIFI_STA);
    _wifiIndex = _services.systemConfig.GetWifiMostRecent();
    _connectionShown = false;
    _wifiAttemptStart = 0;
    StartWifiConnection();
}

void AwaitingStartState::StartWifiConnection()
{
    const uint8_t networkCount = _services.systemConfig.GetWifiCount();
    if (networkCount == 0)
    {
        Serial.println("No Wi-Fi networks configured; entering provisioning mode");
        return;
    }

    _ssid = _services.systemConfig.GetWifiSSID(_wifiIndex);
    const String& password = _services.systemConfig.GetWifiPass(_wifiIndex);
    Serial.printf("Connecting to Wi-Fi %u/%u: %s\n",
                  _wifiIndex + 1, networkCount, _ssid.c_str());

    WiFi.disconnect(false);
    WiFi.begin(_ssid.c_str(), password.c_str());
    _wifiAttemptStart = millis();
}

void AwaitingStartState::HandleWifiConnection()
{
    if (WiFi.status() == WL_CONNECTED)
        return;
    if ((uint32_t)(millis() - _wifiAttemptStart) < WifiAttemptTimeoutMs)
        return;

    const uint8_t networkCount = _services.systemConfig.GetWifiCount();
    if (networkCount == 0)
        return;

    Serial.printf("Wi-Fi connection timeout for network %u\n", _wifiIndex + 1);
    _services.systemConfig.SetWifiMostRecent(0);
    ++_wifiIndex;
    if (_wifiIndex >= networkCount)
        _wifiIndex = 0;
    StartWifiConnection();
}

void AwaitingStartState::Entry()
{
    EntryCommon();
    _network.IndicateFtpMode(false);

    WidgetPosition posTeam(320-64,0);
    TeamIds team = static_cast<TeamIds>(_services.systemConfig.GetTeamId());
    TextureWidget* textureWidget = new TextureWidget(
        UIWidgetIds::TeamID,
        _services.displayManager.GetTextureManager(),posTeam,
        _services.systemConfig.GetTeamFile(team));
    _services.displayManager.Send(std::make_unique<AddWidgetCommand>(textureWidget));
}

void AwaitingStartState::Exit()
{
    RemoveWidgetCommand* removeIcon = new RemoveWidgetCommand(UIWidgetIds::WiFiStatus);
    _services.displayManager.Send(std::unique_ptr<IDisplayCommand>(removeIcon));
    removeIcon = new RemoveWidgetCommand(UIWidgetIds::TeamID);
    _services.displayManager.Send(std::unique_ptr<IDisplayCommand>(removeIcon));
    removeIcon = new RemoveWidgetCommand(UIWidgetIds::IPAdrString);
    _services.displayManager.Send(std::unique_ptr<IDisplayCommand>(removeIcon));
    removeIcon = new RemoveWidgetCommand(UIWidgetIds::SSIDString);
    _services.displayManager.Send(std::unique_ptr<IDisplayCommand>(removeIcon));

    _network.Stop();
    WiFi.disconnect(true);
    WiFi.mode(WIFI_OFF);
}

void AwaitingStartState::RunCommon()
{
    if (WiFi.status() != WL_CONNECTED)
    {
        HandleWifiConnection();
        return;
    }

    if (!_connectionShown)
    {
        Serial.println("Connected");
        Serial.print("IP address: ");
        Serial.println(WiFi.localIP());
        Serial.print("MAC address: ");
        Serial.println(WiFi.macAddress());

        _services.systemConfig.SetWifiMostRecent(_wifiIndex);
        _services.displayManager.Send(std::make_unique<SetTextCommand>(
            UIWidgetIds::IPAdrString, WiFi.localIP().toString().c_str()));
        _services.displayManager.Send(std::make_unique<SetTextCommand>(
            UIWidgetIds::SSIDString, _ssid.c_str()));
        _network.Begin();
        _connectionShown = true;
    }
}

uint16_t AwaitingStartState::Run()
{
    _services.navigation.Update();
    if (_services.systemConfig.GetWifiCount() == 0)
        return SystemStates::Provisioning;

    RunCommon();
    if (WiFi.status() != WL_CONNECTED)
        return SystemStates::AwaitingStart;

    if (_networkShudown)
    {
        if (_exitPacer.Pace())
        {
            Serial.println("Closing");
            return SystemStates::GameInit;
        }
        return SystemStates::AwaitingStart;
    }

    HandleNetworkEvent(_network.Update());
    return SystemStates::AwaitingStart;
}

void AwaitingStartState::HandleNetworkEvent(
    std::unique_ptr<CombatLRNetworkEvent> event)
{
    if (!event)
        return;

    if (event->GetType() == CombatLRNetworkEventType::TeamChanged)
    {
        TeamIds team = static_cast<TeamIds>(_services.systemConfig.GetTeamId());
        _services.displayManager.Send(std::make_unique<SetWidgetTextureCommand>(
            UIWidgetIds::TeamID, _services.systemConfig.GetTeamFile(team)));
    }

    if (event->GetType() == CombatLRNetworkEventType::StartGame)
    {
        auto* startCommand = static_cast<StartGameCommand*>(event.get());
        if (_services.systemTime.Reset(startCommand->GetGameStart().c_str()))
        {
            _networkShudown = true;
            _exitPacer.PacerReset();
        }
    }

    if (event->GetType() == CombatLRNetworkEventType::RefreshGameplan)
    {
        Serial.println("Refreshing game plan after mobile upload");

        if (_services.gamePlan.Load("/gameplan.json"))
        {
            _network.UpdateGamePlanInfo(
                _services.gamePlan.GetVersion(),
                _services.gamePlan.GetProjectName());
            Serial.printf(
                "Game plan refreshed: %s v%d\n",
                _services.gamePlan.GetProjectName().c_str(),
                _services.gamePlan.GetVersion());
        }
        else
        {
            Serial.printf(
                "Game plan refresh failed: %s\n",
                _services.gamePlan.GetError().c_str());
        }
    }
}
