#include "PickupManager.h"

#include <algorithm>

#include "graphics/AddWidgetCommand.h"
#include "graphics/RemoveWidgetCommand.h"

namespace
{
    constexpr uint32_t NO_LIFESPAN = 0;
}

PickupManager::PickupManager(
    const GamePlan& gamePlan,
    DisplayManager& displayManager)
    : _gamePlan(gamePlan),
      _displayManager(displayManager)
{
}

void PickupManager::Update(
    uint32_t gameTimeSeconds,
    int currentZoneIndex,
    bool allowActivation)
{
    const std::vector<Zone>& zones = _gamePlan.GetZones();

    if (allowActivation &&
        currentZoneIndex >= 0 &&
        currentZoneIndex < static_cast<int>(zones.size()))
    {
        const Zone& zone = zones[static_cast<size_t>(currentZoneIndex)];

        if (IsZoneActive(zone, gameTimeSeconds))
        {
            for (const auto& entry : zone.pickups)
            {
                const Pickup& pickup = entry.second;

                // The GamePlan retains every candidate. In the legacy
                // non-Meshtastic mode only the allocated subset is active.
                const uint32_t zoneTimeSeconds =
                    gameTimeSeconds - zone.startTime;

                // With no proximity display radius, use the randomised
                // allocation. With a positive radius, retain every candidate
                // and let visibility be determined by player distance.
                const bool useRandomSelection =
                    _gamePlan.GetShowPickupsWithin() == 0.0f;

                if ((useRandomSelection && !pickup.allocated) ||
                    (!_gameActive && pickup.spawnTimeSeconds > 0) ||
                    !IsPickupActive(pickup, zoneTimeSeconds) ||
                    FindActivePickup(pickup.id) != nullptr)
                {
                    continue;
                }

                ActivatePickup(zone, pickup);
            }
        }
    }

    // Expiry is independent of whether new pickups may be activated.
    for (int i = static_cast<int>(_activePickups.size()) - 1; i >= 0; --i)
    {
        const ActivePickup& active = _activePickups[static_cast<size_t>(i)];

        if (active.zone == nullptr || active.pickup == nullptr ||
            !IsZoneActive(*active.zone, gameTimeSeconds) ||
            !IsPickupActive(
                *active.pickup,
                gameTimeSeconds - active.zone->startTime))
        {
            const uint32_t id = active.id;
            DeactivatePickup(id);
        }
    }

    UpdateWidgetVisibility();
}

void PickupManager::RemoveZone(uint32_t zoneId)
{
    const size_t zoneIndex = zoneId & ~GamePlan::ZoneWidgetIdBase;
    const std::vector<Zone>& zones = _gamePlan.GetZones();

    if (zoneIndex >= zones.size())
        return;

    const Zone& zone = zones[zoneIndex];

    for (const auto& entry : zone.pickups)
    {
        const uint32_t pickupId = entry.second.id;
        ActivePickup* active = FindActivePickup(pickupId);

        if (active != nullptr)
        {
            RemovePickupWidget(*active);
            _activePickups.erase(
                std::remove_if(
                    _activePickups.begin(),
                    _activePickups.end(),
                    [pickupId](const ActivePickup& item)
                    {
                        return item.id == pickupId;
                    }),
                _activePickups.end());
        }
    }
}

void PickupManager::Reset()
{
    for (ActivePickup& pickup : _activePickups)
        RemovePickupWidget(pickup);

    _activePickups.clear();
    _hasPlayerPosition = false;
}

void PickupManager::SetPlayerPosition(const GameCoordinate& playerPosition)
{
    _playerPosition = playerPosition;
    _hasPlayerPosition = true;
    UpdateWidgetVisibility();
}

void PickupManager::SetGameActive(bool active)
{
    _gameActive = active;
    UpdateWidgetVisibility();
}

bool PickupManager::IsZoneActive(
    const Zone& zone,
    uint32_t gameTimeSeconds) const
{
    if (gameTimeSeconds < zone.startTime)
        return false;

    // The final zone has no successor to hand over to, so its
    // configured lifespan must not make the game lose its current zone.
    const std::vector<Zone>& zones = _gamePlan.GetZones();
    if (!zones.empty() && &zone == &zones.back())
        return true;

    if (zone.lifespanSeconds == NO_LIFESPAN)
        return true;

    return gameTimeSeconds < zone.startTime + zone.lifespanSeconds;
}

bool PickupManager::IsPickupActive(
    const Pickup& pickup,
    uint32_t zoneTimeSeconds) const
{
    // Spawn time is relative to the start of the containing zone.
    if (zoneTimeSeconds < pickup.spawnTimeSeconds)
        return false;

    // A zero lifespan means the pickup remains available until claimed
    // or the zone itself ends.
    if (pickup.lifespanSeconds == NO_LIFESPAN)
        return true;

    // Keep it active through the final lifespan second; expire only once
    // zone time has moved beyond spawn time + lifespan.
    return zoneTimeSeconds - pickup.spawnTimeSeconds <= pickup.lifespanSeconds;
}

void PickupManager::ActivatePickup(
    const Zone& zone,
    const Pickup& pickup)
{
    ActivePickup active{};
    active.id = pickup.id;
    active.zoneId = zone.id;
    active.position = pickup.GetPosition();
    active.type = pickup.type;
    active.claimed = false;
    active.widgetVisible = false;
    active.zone = &zone;
    active.pickup = &pickup;
    _activePickups.push_back(active);

}


void PickupManager::UpdateWidgetVisibility()
{
    const float radiusMetres = _gamePlan.GetShowPickupsWithin();
    const bool useRandomSelection = radiusMetres == 0.0f;
    const bool showAllPickups = radiusMetres < 0.0f;
    const float radiusSquared =
        showAllPickups || useRandomSelection
            ? 0.0f
            : radiusMetres * radiusMetres;

    for (ActivePickup& pickup : _activePickups)
    {
        if (pickup.claimed)
        {
            RemovePickupWidget(pickup);
            continue;
        }

        // A pickup with a scheduled spawn time is shared by all players:
        // once activated, it is always shown regardless of player distance.
        const bool hasSpawnTime =
            pickup.pickup != nullptr &&
            pickup.pickup->spawnTimeSeconds > 0;

        const bool isAllocated =
            pickup.pickup != nullptr && pickup.pickup->allocated;

        bool shouldBeVisible = false;

        if (hasSpawnTime)
        {
            shouldBeVisible = _gameActive;
        }
        else if (showAllPickups)
        {
            // No allocation or distance checks are needed in show-all mode.
            shouldBeVisible = true;
        }
        else if (useRandomSelection)
        {
            shouldBeVisible = isAllocated;
        }
        else if (_hasPlayerPosition)
        {
            const float east = static_cast<float>(pickup.position.east - _playerPosition.east);
            const float north = static_cast<float>(pickup.position.north - _playerPosition.north);
            shouldBeVisible =
                east * east + north * north <= radiusSquared;
        }

        if (shouldBeVisible && !pickup.widgetVisible)
        {
            pickup.widgetVisible = AddPickupWidget(pickup);

            // Notify only when a scheduled pickup is successfully displayed.
            if (pickup.widgetVisible &&
                hasSpawnTime)
            {
                NotifyPickupActivated(pickup.id);
            }
        }
        else if (!shouldBeVisible && pickup.widgetVisible)
        {
            RemovePickupWidget(pickup);
        }
    }
}

bool PickupManager::AddPickupWidget(const ActivePickup& pickup)
{
    const char* filename = nullptr;

    switch (pickup.type)
    {
        case PickupTypes::Health: filename = "/health.bmp"; break;
        case PickupTypes::Ammo: filename = "/reload.bmp"; break;
        case PickupTypes::WeaponBonus: filename = "/weapon.bmp"; break;
        default: return false;
    }

    return _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new AddWidgetCommand(
                pickup.id,
                WidgetType::Pickup,
                pickup.position,
                filename,
                pickup.type)));
}

void PickupManager::RemovePickupWidget(ActivePickup& pickup)
{
    if (!pickup.widgetVisible)
        return;

    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new RemoveWidgetCommand(pickup.id)));
    pickup.widgetVisible = false;
}

void PickupManager::DeactivatePickup(uint32_t pickupId)
{
    if (FindActivePickup(pickupId) == nullptr)
        return;

    ActivePickup* active = FindActivePickup(pickupId);
    if (active != nullptr)
        RemovePickupWidget(*active);

    NotifyPickupDeactivated(pickupId);

    _activePickups.erase(
        std::remove_if(
            _activePickups.begin(),
            _activePickups.end(),
            [pickupId](const ActivePickup& item)
            {
                return item.id == pickupId;
            }),
        _activePickups.end());
}

PickupManager::ActivePickup* PickupManager::FindActivePickup(uint32_t pickupId)
{
    for (ActivePickup& item : _activePickups)
        if (item.id == pickupId)
            return &item;
    return nullptr;
}

const PickupManager::ActivePickup* PickupManager::FindActivePickup(uint32_t pickupId) const
{
    for (const ActivePickup& item : _activePickups)
        if (item.id == pickupId)
            return &item;
    return nullptr;
}

bool PickupManager::GetPickupsWithin(
    const GameCoordinate& playerPosition,
    std::vector<PickupInfo>& results) const
{
    results.clear();

    const float radiusMetres = _gamePlan.GetPickupRadius();

    if (radiusMetres < 0.0f)
        return false;

    const float radiusSquared = radiusMetres * radiusMetres;

    for (const ActivePickup& item : _activePickups)
    {
        if (item.claimed)
            continue;

        const float east = static_cast<float>(item.position.east - playerPosition.east);
        const float north = static_cast<float>(item.position.north - playerPosition.north);
        if (east * east + north * north > radiusSquared)
            continue;

        PickupInfo info{};
        info.id = item.id;
        info.position = item.position;
        info.type = item.type;
        results.push_back(info);
    }

    return !results.empty();
}

bool PickupManager::ClaimPickup(uint32_t pickupId)
{
    if (!_gameActive)
        return false;

    Serial.printf("Claiming pickup ID %d\n", static_cast<uint16_t>(pickupId));

    ActivePickup* item = FindActivePickup(pickupId);
    if (item == nullptr || item->claimed)
        return false;

    item->claimed = true;
    RemovePickupWidget(*item);

    Serial.println("Claimed");
    return true;
}

void PickupManager::AddPickupEventListener(IPickupEvent* listener)
{
    if (listener == nullptr)
        return;

    if (std::find(_listeners.begin(), _listeners.end(), listener) == _listeners.end())
        _listeners.push_back(listener);
}

void PickupManager::RemovePickupEventListener(IPickupEvent* listener)
{
    _listeners.erase(
        std::remove(_listeners.begin(), _listeners.end(), listener),
        _listeners.end());
}

void PickupManager::EnableCallbacks(bool enabled)
{
    _callbacksEnabled = enabled;
}

void PickupManager::NotifyPickupActivated(uint32_t pickupId)
{
    if (!_callbacksEnabled)
        return;

    for (IPickupEvent* listener : _listeners)
        if (listener != nullptr)
            listener->PickupActivated(pickupId);
}

void PickupManager::NotifyPickupDeactivated(uint32_t pickupId)
{
    if (!_callbacksEnabled)
        return;

    for (IPickupEvent* listener : _listeners)
        if (listener != nullptr)
            listener->PickupDeactivated(pickupId);
}
