#include "statemachine/FTPState.h"
#include "graphics/DisplayManager.h"
#include "graphics/TextureManager.h"
#include "widgets/TextureWidget.h"
#include "widgets/UIWidgetIds.h"
#include "statemachine/SystemStates.h"
#include "graphics/AddWidgetCommand.h"


FtpState* FtpState::_ftpCallbackInstance = nullptr;


FtpState::FtpState(CombatLRServices& services):
    AwaitingStartState(services),
    _ftpServer(nullptr), _ftpInitDone(false), _lastTransferLogBytes(0)
{
    
}


void FtpState::Entry()
{
    EntryCommon();
    _network.IndicateFtpMode(true);

    _ftpCallbackInstance = this;

    TextureWidget* textureWidget = nullptr;
     WidgetPosition posFTP(320-64,0);

    textureWidget  = new TextureWidget(UIWidgetIds::TeamID,
        _services.displayManager.GetTextureManager(),posFTP,"/ftp.bmp");  
    _services.displayManager.Send(std::make_unique<AddWidgetCommand>(textureWidget));    
}


void FtpState::Exit() 
{
    if (_ftpCallbackInstance == this)
    {
        _ftpCallbackInstance = nullptr;
    }
}

uint16_t FtpState::Run() 
{
    
    RunCommon();

    if (WiFi.status() != WL_CONNECTED)
    {
        return SystemStates::Ftp;
    }



    if(!_ftpInitDone)
    {
        StartFTP();
    }
    else
    {
        RunFTP();
    }
    HandleNetworkEvent(_network.Update());  // Keep discovery and command handling active
    return SystemStates::Ftp;
} 




void FtpState::RunFTP()
{
    if(_ftpServer != nullptr)
    {
        _ftpServer->handleFTP();
    }
}


void FtpState::FtpCallback(
    FtpOperation operation,
    uint32_t freeSpace,
    uint32_t totalSpace)
{
    if (_ftpCallbackInstance != nullptr)
    {
        _ftpCallbackInstance->HandleFtpCallback(
            operation,
            freeSpace,
            totalSpace);
    }
}


void FtpState::FtpTransferCallback(
    FtpTransferOperation operation,
    const char* name,
    uint32_t transferredSize)
{
    if (_ftpCallbackInstance != nullptr)
    {
        _ftpCallbackInstance->HandleFtpTransferCallback(
            operation,
            name,
            transferredSize);
    }
}


void FtpState::HandleFtpTransferCallback(
    FtpTransferOperation operation,
    const char* name,
    uint32_t transferredSize)
{
    const char* fileName = name != nullptr ? name : "(unknown)";

    switch (operation)
    {
        case FTP_UPLOAD_START:
            _lastTransferLogBytes = 0;
            Serial.printf("FTP upload started: %s\n", fileName);
            break;

        case FTP_UPLOAD:
            // The library calls this for each received block. Log at
            // intervals rather than flooding the serial port.
            if (transferredSize >= _lastTransferLogBytes + 256 * 1024)
            {
                _lastTransferLogBytes = transferredSize;
                Serial.printf(
                    "FTP upload progress: %s - %lu bytes\n",
                    fileName,
                    static_cast<unsigned long>(transferredSize));
            }
            break;

        case FTP_TRANSFER_STOP:
            Serial.printf(
                "FTP upload completed: %s - %lu bytes\n",
                fileName,
                static_cast<unsigned long>(transferredSize));
            break;

        case FTP_TRANSFER_ERROR:
            Serial.printf(
                "FTP upload failed: %s - %lu bytes received\n",
                fileName,
                static_cast<unsigned long>(transferredSize));
            break;

        default:
            break;
    }
}


void FtpState::HandleFtpCallback(
    FtpOperation operation,
    uint32_t freeSpace,
    uint32_t totalSpace)
{
    switch (operation)
    {
        case FTP_CONNECT:
            Serial.println("FTP client connected");
            _services.displayManager.EnableRendering(false);
            break;

        case FTP_DISCONNECT:
            Serial.println("FTP client disconnected");
            _services.displayManager.EnableRendering(true);
            break;

        case FTP_FREE_SPACE_CHANGE:
            Serial.print("FTP free space: ");
            Serial.print(freeSpace);
            Serial.print(" / ");
            Serial.println(totalSpace);
            break;
    }
}



void FtpState::StartFTP()
{
    if(_ftpServer == nullptr)
    {
        Serial.println("Starting FTP server");
        _ftpServer = new FtpServer();

        _ftpCallbackInstance = this;

        _ftpServer->setCallback(
            FtpState::FtpCallback);

        _ftpServer->setTransferCallback(
            FtpState::FtpTransferCallback);

        _ftpServer->begin(_services.systemConfig.GetFtpUser().c_str(), _services.systemConfig.GetFtpPass().c_str());
        _ftpInitDone = true;
    }
}
