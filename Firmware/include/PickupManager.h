#pragma once

#include <Arduino.h>
#include <deque>
#include <vector>

#include "GamePlan.h"
#include "IPickupEvent.h"
#include "graphics/DisplayManager.h"

class PickupManager
{
public:
    struct PickupInfo
    {
        uint32_t id;
        GameCoordinate position;
        PickupTypes type;
    };

    PickupManager(
        const GamePlan& gamePlan,
        DisplayManager& displayManager);

    void Update(
        uint32_t gameTimeSeconds,
        int currentZoneIndex,
        bool allowActivation);

    void RemoveZone(uint32_t zoneId);
    void Reset();
    void SetPlayerPosition(const GameCoordinate& playerPosition);
    void SetGameActive(bool active);

    bool GetPickupsWithin(
        const GameCoordinate& playerPosition,
        std::vector<PickupInfo>& results) const;

    bool ClaimPickup(uint32_t pickupId);

    void AddPickupEventListener(IPickupEvent* listener);
    void RemovePickupEventListener(IPickupEvent* listener);
    void EnableCallbacks(bool enabled);

private:
    struct ActivePickup
    {
        uint32_t id;
        uint32_t zoneId;
        GameCoordinate position;
        PickupTypes type;
        bool claimed;
        bool widgetVisible;
        const Zone* zone;
        const Pickup* pickup;
    };

    const GamePlan& _gamePlan;
    DisplayManager& _displayManager;
    std::vector<ActivePickup> _activePickups;
    std::deque<IPickupEvent*> _listeners;
    bool _callbacksEnabled = true;
    bool _gameActive = true;
    bool _hasPlayerPosition = false;
    GameCoordinate _playerPosition{};

    bool IsZoneActive(const Zone& zone, uint32_t gameTimeSeconds) const;
    bool IsPickupActive(const Pickup& pickup, uint32_t zoneTimeSeconds) const;
    void ActivatePickup(const Zone& zone, const Pickup& pickup);
    void UpdateWidgetVisibility();
    bool AddPickupWidget(const ActivePickup& pickup);
    void RemovePickupWidget(ActivePickup& pickup);
    void DeactivatePickup(uint32_t pickupId);
    void NotifyPickupActivated(uint32_t pickupId);
    void NotifyPickupDeactivated(uint32_t pickupId);
    ActivePickup* FindActivePickup(uint32_t pickupId);
    const ActivePickup* FindActivePickup(uint32_t pickupId) const;
};
