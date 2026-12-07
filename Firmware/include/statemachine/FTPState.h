#include "statemachine/AwaitingStartState.h"

#include "statemachine/Services.h"


class FtpState : public AwaitingStartState
{
public:
    FtpState(CombatLRServices& services);

        
    void Entry() override;
    void Exit() override;
    uint16_t Run() override;

private:
    static FtpState* _ftpCallbackInstance;
    static void FtpCallback(
        FtpOperation operation,
        uint32_t freeSpace,
        uint32_t totalSpace);

    static void FtpTransferCallback(
        FtpTransferOperation operation,
        const char* name,
        uint32_t transferredSize);

    void HandleFtpCallback(
        FtpOperation operation,
        uint32_t freeSpace,
        uint32_t totalSpace);

    void HandleFtpTransferCallback(
        FtpTransferOperation operation,
        const char* name,
        uint32_t transferredSize);

    void RunFTP();
    void StartFTP();

    FtpServer *  _ftpServer;
    bool _ftpInitDone;
    uint32_t _lastTransferLogBytes;

};