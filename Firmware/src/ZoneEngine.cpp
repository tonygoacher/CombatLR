#include "ZoneEngine.h"

#include <algorithm>
#include <cmath>

#include "graphics/AddZoneCommand.h"
#include "graphics/RemoveWidgetCommand.h"
#include "graphics/SetWidgetColourCommand.h"
#include "graphics/SetZoneGeometryCommand.h"

namespace
{
    constexpr uint32_t NO_LIFESPAN = 0;
    constexpr uint32_t ZONE_IMMINENT_SECONDS = 20;
    constexpr uint32_t ZONE_TRANSITION_UPDATE_MS = 100;
}

ZoneEngine::ZoneEngine(
    const GamePlan& gamePlan,
    DisplayManager& displayManager,
    PickupManager& pickupManager)
    :
    _pacer(true),
    _gamePlan(gamePlan),
    _displayManager(displayManager),
    _pickupManager(pickupManager),
    _transitionPacer(true),
    _callbacksEnabled(true)
{
    _pacer.SetPace(UpdateRate);
    _transitionPacer.SetPace(
        ZONE_TRANSITION_UPDATE_MS);
}

void ZoneEngine::Update(
    uint32_t gameTimeSeconds)
{
    /*
     * Game state is evaluated only when the supplied game
     * time moves to a new second.
     */
    if (gameTimeSeconds != _lastGameTimeSecond)
    {
        Serial.printf("ZoneEngine T:%d\n", gameTimeSeconds);
        _lastGameTimeSecond =
            gameTimeSeconds;

        UpdateZones(
            gameTimeSeconds);

        UpdatePickups(
            gameTimeSeconds);
    }

    /*
     * Visual transition movement is independently paced.
     */
    if (_zoneTransitionActive &&
        _transitionPacer.Pace())
    {
        UpdateZoneTransition();
    }
}

void ZoneEngine::SetPlayerPosition(const GameCoordinate& playerPosition)
{
    _pickupManager.SetPlayerPosition(playerPosition);
}

void ZoneEngine::SetGameActive(bool active)
{
    _pickupManager.SetGameActive(active);
}

void ZoneEngine::UpdateZones(
    uint32_t gameTimeSeconds)
{
    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    /*
     * Find the newest zone whose start time has been
     * reached. We deliberately do not use IsZoneActive()
     * here because a zone which is currently in its
     * transition/overlap period is still the current zone.
     */
    int newestStartedZone = -1;


    for (size_t i = 0; i < zones.size(); ++i)
    {
        if (gameTimeSeconds >= zones[i].startTime)
        {
            newestStartedZone =
                static_cast<int>(i);
        }
    }

    /*
     * Initial activation.
     */
    if (_currentZoneIndex < 0 &&
        newestStartedZone >= 0)
    {
        ActivateZone(
            newestStartedZone);

        _currentZoneIndex =
            newestStartedZone;
    }

    /*
     * Start the visual transition before the new zone's
     * start time. The duration is simply the difference
     * between the two GamePlan start times.
     *
     * This is deliberately started by the imminent-zone
     * mechanism, so the transition can last for the whole
     * overlap period rather than merely the final 20s.
     */
    if (!_zoneTransitionActive &&
        _currentZoneIndex >= 0 &&
        _currentZoneIndex + 1 <
            static_cast<int>(zones.size()))
    {
        const Zone& fromZone =
            zones[
                static_cast<size_t>(
                    _currentZoneIndex)];

        const Zone& toZone =
            zones[
                static_cast<size_t>(
                    _currentZoneIndex + 1)];

        const uint32_t fromEnd =
            fromZone.startTime +
            fromZone.lifespanSeconds;

        if (fromZone.lifespanSeconds != NO_LIFESPAN &&
            toZone.startTime < fromEnd)
        {
            const uint32_t overlapSeconds =
                fromEnd - toZone.startTime;

            const uint32_t transitionStartTime =
                toZone.startTime - overlapSeconds;

            if (gameTimeSeconds >= transitionStartTime &&
                gameTimeSeconds < toZone.startTime)
            {
                StartZoneTransition(
                    _currentZoneIndex,
                    _currentZoneIndex + 1);
            }
        }
    }

    /*
     * The new zone takes ownership exactly at its start
     * time. The renderer does not perform this operation.
     */
    if (_zoneTransitionActive)
    {
        const Zone& toZone =
            zones[
                static_cast<size_t>(
                    _zoneTransition.toZoneIndex)];
        
       

        if (gameTimeSeconds >= toZone.startTime)
        {
            CompleteZoneTransition();
        }
    }

    /*
     * Handle ordinary expiry for zones which are not
     * involved in the transition hand-over.
     */
    for (int i =
             static_cast<int>(
                 _activeObjects.size()) - 1;
         i >= 0;
         --i)
    {
        ActiveGameObject& object =
            _activeObjects[
                static_cast<size_t>(i)];

        if (object.type !=
            WidgetType::Zone)
        {
            continue;
        }

        if (_zoneTransitionActive &&
            object.id ==
                zones[
                    static_cast<size_t>(
                        _zoneTransition.fromZoneIndex)].id)
        {
            continue;
        }

        int zoneIndex = -1;

        for (size_t z = 0; z < zones.size(); ++z)
        {
            if (zones[z].id == object.id)
            {
                zoneIndex =
                    static_cast<int>(z);
                break;
            }
        }

        if (zoneIndex < 0)
        {
            continue;
        }

        if (!IsZoneActive(
                zones[
                    static_cast<size_t>(
                        zoneIndex)],
                gameTimeSeconds))
        {
            DeactivateZone(
                zoneIndex);

            if (zoneIndex ==
                _currentZoneIndex)
            {
                _currentZoneIndex = -1;
            }
        }
    }

    /*
     * The current zone is green. Older overlapping zones
     * are yellow. The moving zone's flashing is handled
     * separately by UpdateZoneTransition().
     */
    int newestActiveZone = -1;

    for (size_t i = 0; i < zones.size(); ++i)
    {
        if (IsZoneActive(
                zones[i],
                gameTimeSeconds))
        {
            newestActiveZone =
                static_cast<int>(i);
        }
    }

    if (newestActiveZone >= 0)
    {
        for (size_t i = 0; i < zones.size(); ++i)
        {
            ActiveGameObject* object =
                FindActiveObject(
                    zones[i].id);

            if (object == nullptr)
            {
                continue;
            }

            if (_zoneTransitionActive &&
                static_cast<int>(i) ==
                    _zoneTransition.fromZoneIndex)
            {
                continue;
            }

        }
    }

    /*
     * Zone imminent notification.
     *
     * This is independent of transition start. It remains
     * a one-shot notification for the configured threshold.
     */


    int imminentZone = -1;

    for (size_t i = 0; i < zones.size(); ++i)
    {
        const Zone& zone = zones[i];

        if (i == 0)
        {
            continue;
        }

        const Zone& previousZone =
            zones[i - 1];

        if (previousZone.lifespanSeconds ==
            NO_LIFESPAN)
        {
            continue;
        }

        const uint32_t previousZoneEnd =
            previousZone.startTime +
            previousZone.lifespanSeconds;

        if (zone.startTime >= previousZoneEnd)
        {
            continue;
        }

        const uint32_t overlapSeconds =
            previousZoneEnd -
            zone.startTime;

        const uint32_t transitionStartTime =
            zone.startTime -
            overlapSeconds;

        if (gameTimeSeconds < transitionStartTime)
        {
            const uint32_t timeToTransition =
                transitionStartTime -
                gameTimeSeconds;

            if (timeToTransition <=
                ZONE_IMMINENT_SECONDS)
            {
                imminentZone =
                    static_cast<int>(i);
                break;
            }
        }
    }

    if (imminentZone >= 0)
    {
        if (_imminentZoneIndex !=
            imminentZone)
        {
            const Zone& zone =
                zones[
                    static_cast<size_t>(
                        imminentZone)];

            const Zone& previousZone =
                zones[
                    static_cast<size_t>(
                        imminentZone - 1)];

            const uint32_t previousZoneEnd =
                previousZone.startTime +
                previousZone.lifespanSeconds;

            const uint32_t overlapSeconds =
                previousZoneEnd -
                zone.startTime;

            const uint32_t transitionStartTime =
                zone.startTime -
                overlapSeconds;

            NotifyZoneMoveImminent(
                zone,
                imminentZone,
                transitionStartTime -
                    gameTimeSeconds);

            _imminentZoneIndex =
                imminentZone;
        }
    }

    if (imminentZone >= 0)
    {
        if (_imminentZoneIndex !=
            imminentZone)
        {
            const Zone& zone =
                zones[
                    static_cast<size_t>(
                        imminentZone)];

            NotifyZoneMoveImminent(
                zone,
                imminentZone,
                zone.startTime -
                    gameTimeSeconds);

            _imminentZoneIndex =
                imminentZone;
        }
    }
    else
    {
        _imminentZoneIndex = -1;
    }
}

void ZoneEngine::UpdatePickups(
    uint32_t gameTimeSeconds)
{
    // Keep the current zone's pickups activating during visual transitions.
    // PickupManager still checks the zone's actual active time, so pickups
    // belonging to a future zone cannot appear before that zone starts.
    _pickupManager.Update(
        gameTimeSeconds,
        _currentZoneIndex,
        true);
}

bool ZoneEngine::GetCurrentZoneGeometry(
    GameCoordinate& centre,
    double& radius) const
{
    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    if (_currentZoneIndex < 0 ||
        _currentZoneIndex >=
            static_cast<int>(zones.size()))
    {
        return false;
    }

    const Zone& zone =
        zones[
            static_cast<size_t>(
                _currentZoneIndex)];

    if (!_zoneTransitionActive)
    {
        centre = GameCoordinate(
            zone.eastMetres,
            zone.northMetres);
        radius = zone.radiusMetres;
        return true;
    }

    if (_zoneTransition.fromZoneIndex < 0 ||
        _zoneTransition.toZoneIndex < 0 ||
        _zoneTransition.fromZoneIndex >=
            static_cast<int>(zones.size()) ||
        _zoneTransition.toZoneIndex >=
            static_cast<int>(zones.size()))
    {
        return false;
    }

    const Zone& fromZone =
        zones[
            static_cast<size_t>(
                _zoneTransition.fromZoneIndex)];

    const Zone& toZone =
        zones[
            static_cast<size_t>(
                _zoneTransition.toZoneIndex)];

    const uint32_t elapsedMillis =
        millis() -
        _transitionStartMillis;

    float progress = 1.0f;

    if (_transitionDurationMillis != 0)
    {
        progress =
            static_cast<float>(
                elapsedMillis) /
            static_cast<float>(
                _transitionDurationMillis);

        if (progress > 1.0f)
        {
            progress = 1.0f;
        }
    }

    centre = GameCoordinate(
        fromZone.eastMetres +
            (toZone.eastMetres -
             fromZone.eastMetres) *
            progress,
        fromZone.northMetres +
            (toZone.northMetres -
             fromZone.northMetres) *
            progress);

    radius =
        fromZone.radiusMetres +
        (toZone.radiusMetres -
         fromZone.radiusMetres) *
        progress;

    return true;
}

void ZoneEngine::UpdateZoneTransition()
{
    if (!_zoneTransitionActive)
    {
        return;
    }

    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    if (_zoneTransition.fromZoneIndex < 0 ||
        _zoneTransition.toZoneIndex < 0 ||
        _zoneTransition.fromZoneIndex >=
            static_cast<int>(zones.size()) ||
        _zoneTransition.toZoneIndex >=
            static_cast<int>(zones.size()))
    {
        _zoneTransitionActive = false;
        return;
    }

    const Zone& fromZone =
        zones[
            static_cast<size_t>(
                _zoneTransition.fromZoneIndex)];

    GameCoordinate centre;
    double radius;

    if (!GetCurrentZoneGeometry(
            centre,
            radius))
    {
        return;
    }

    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new SetZoneGeometryCommand(
                fromZone.id,
                centre,
                radius)));

    _redshift += 2;
    if (_redshift > 0x1f)
    {
        _redshift = RedshiftMin;
    }

    const uint32_t colour =
        _redshift << 11;

    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new SetWidgetColourCommand(
                fromZone.id,
                colour)));
}

void ZoneEngine::StartZoneTransition(
    int fromZoneIndex,
    int toZoneIndex)
{
    Serial.println("Zone moving");
    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    if (fromZoneIndex < 0 ||
        toZoneIndex < 0 ||
        fromZoneIndex >=
            static_cast<int>(zones.size()) ||
        toZoneIndex >=
            static_cast<int>(zones.size()) ||
        toZoneIndex <= fromZoneIndex)
    {
        return;
    }

    const Zone& fromZone =
        zones[
            static_cast<size_t>(
                fromZoneIndex)];

    const Zone& toZone =
        zones[
            static_cast<size_t>(
                toZoneIndex)];

    if (toZone.startTime <=
        fromZone.startTime)
    {
        return;
    }

    const uint32_t fromEnd =
        fromZone.startTime +
        fromZone.lifespanSeconds;

    if (fromZone.lifespanSeconds == NO_LIFESPAN ||
        toZone.startTime >= fromEnd)
    {
        return;
    }

    _zoneTransition.fromZoneIndex =
        fromZoneIndex;

    _zoneTransition.toZoneIndex =
        toZoneIndex;

    _zoneTransitionActive =
        true;

    const uint32_t overlapSeconds =
        fromEnd - toZone.startTime;

    _transitionDurationMillis =
        overlapSeconds * 1000UL;

    /*
     * The transition starts at:
     *
     *     next zone start - overlap
     *
     * and finishes exactly when the next zone starts.
     */
    _transitionStartMillis =
        millis();

    _transitionPacer.PacerReset();

    /*
     * Start at the old zone's exact geometry.
     */
    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new SetZoneGeometryCommand(
                fromZone.id,
                GameCoordinate(
                    fromZone.eastMetres,
                    fromZone.northMetres),
                fromZone.radiusMetres)));

    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new SetWidgetColourCommand(
                fromZone.id,
                TFT_YELLOW)));

    NotifyZoneStartedMoving(
        toZone,
        toZoneIndex);
}

void ZoneEngine::CompleteZoneTransition()
{
    if (!_zoneTransitionActive)
    {
        return;
    }

    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    const int oldZoneIndex =
        _zoneTransition.fromZoneIndex;

    const int newZoneIndex =
        _zoneTransition.toZoneIndex;

    if (oldZoneIndex < 0 ||
        newZoneIndex < 0 ||
        oldZoneIndex >=
            static_cast<int>(zones.size()) ||
        newZoneIndex >=
            static_cast<int>(zones.size()))
    {
        _zoneTransitionActive = false;
        return;
    }

    const Zone& oldZone =
        zones[
            static_cast<size_t>(
                oldZoneIndex)];

    // The old zone may still be within its configured lifespan after
    // the hand-over. Remove its visual zone marker now, but retain the
    // active-zone record and pickups until the old zone actually expires.
    // The normal expiry pass will then remove the remaining objects.
    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new RemoveWidgetCommand(oldZone.id)));

    _zoneTransitionActive =
        false;

    ActivateZone(
        newZoneIndex);

    _currentZoneIndex =
        newZoneIndex;

    NotifyNewZoneActive(
        zones[
            static_cast<size_t>(
                newZoneIndex)],
        newZoneIndex);
}

bool ZoneEngine::IsZoneActive(
    const Zone& zone,
    uint32_t gameTimeSeconds) const
{
    if (gameTimeSeconds <
        zone.startTime)
    {
        return false;
    }

    if (zone.lifespanSeconds ==
        NO_LIFESPAN)
    {
        return true;
    }

    const uint32_t expiry =
        zone.startTime +
        zone.lifespanSeconds;

    return gameTimeSeconds < expiry;
}

void ZoneEngine::ActivateZone(
    int zoneIndex)
{
    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    if (zoneIndex < 0 ||
        zoneIndex >=
            static_cast<int>(zones.size()))
    {
        return;
    }

    const Zone& zone =
        zones[
            static_cast<size_t>(
                zoneIndex)];

    AddZoneCommand* command =
        new AddZoneCommand(
            zone.id,
            GameCoordinate(
                zone.eastMetres,
                zone.northMetres),
            zone.radiusMetres,
            TFT_GREEN);

    if (!_displayManager.Send(
            std::unique_ptr<IDisplayCommand>(
                command)))
    {
        delete command;
        return;
    }

    ActiveGameObject object;

    object.id =
        zone.id;

    object.position =
        GameCoordinate(
            zone.eastMetres,
            zone.northMetres);

    object.type =
        WidgetType::Zone;

    object.claimed =
        false;

    _activeObjects.push_back(
        object);
}

void ZoneEngine::DeactivateZone(
    int zoneIndex)
{
    const std::vector<Zone>& zones =
        _gamePlan.GetZones();

    if (zoneIndex < 0 ||
        zoneIndex >=
            static_cast<int>(zones.size()))
    {
        return;
    }

    const Zone& zone =
        zones[
            static_cast<size_t>(
                zoneIndex)];

    RemoveZoneObjects(
        zone.id);
}

void ZoneEngine::RemoveActiveObject(
    uint32_t objectId)
{
    _activeObjects.erase(
        std::remove_if(
            _activeObjects.begin(),
            _activeObjects.end(),
            [objectId](
                const ActiveGameObject& object)
            {
                return object.id ==
                    objectId;
            }),
        _activeObjects.end());
}

void ZoneEngine::RemoveZoneObjects(
    uint32_t zoneId)
{
    const size_t zoneIndex = zoneId & ~GamePlan::ZoneWidgetIdBase;
    const std::vector<Zone>& zones = _gamePlan.GetZones();

    if (zoneIndex >= zones.size())
        return;

    const Zone& zone = zones[zoneIndex];

    _displayManager.Send(
        std::unique_ptr<IDisplayCommand>(
            new RemoveWidgetCommand(zone.id)));

    RemoveActiveObject(zone.id);

    // PickupManager owns every pickup widget and its active state.
    _pickupManager.RemoveZone(zoneId);
}


void ZoneEngine::RemoveObjectsInCurrentZone()
{
    RemoveZoneObjects(_currentZoneIndex);
}


ActiveGameObject*
ZoneEngine::FindActiveObject(
    uint32_t objectId)
{
    for (ActiveGameObject& object :
         _activeObjects)
    {
        if (object.id ==
            objectId)
        {
            return &object;
        }
    }

    return nullptr;
}

const ActiveGameObject*
ZoneEngine::FindActiveObject(
    uint32_t objectId) const
{
    for (const ActiveGameObject& object :
         _activeObjects)
    {
        if (object.id ==
            objectId)
        {
            return &object;
        }
    }

    return nullptr;
}

bool ZoneEngine::GetPickupsWithin(
    const GameCoordinate& playerPosition,
    std::vector<PickupInfo>& results) const
{
    return _pickupManager.GetPickupsWithin(
        playerPosition,
        results);
}

bool ZoneEngine::ClaimPickup(uint32_t pickupId)
{
    return _pickupManager.ClaimPickup(pickupId);
}

void ZoneEngine::AddPickupEventListener(IPickupEvent* listener)
{
    _pickupManager.AddPickupEventListener(listener);
}

void ZoneEngine::RemovePickupEventListener(IPickupEvent* listener)
{
    _pickupManager.RemovePickupEventListener(listener);
}

void ZoneEngine::AddZoneEventListener(
    IZoneEvent* listener)
{
    if (listener == nullptr)
    {
        return;
    }

    if (std::find(
            _zoneEventListeners.begin(),
            _zoneEventListeners.end(),
            listener) ==
        _zoneEventListeners.end())
    {
        _zoneEventListeners.push_back(
            listener);
    }
}

void ZoneEngine::RemoveZoneEventListener(
    IZoneEvent* listener)
{
    _zoneEventListeners.erase(
        std::remove(
            _zoneEventListeners.begin(),
            _zoneEventListeners.end(),
            listener),
        _zoneEventListeners.end());
}

void ZoneEngine::NotifyZoneMoveImminent(
    const Zone& zone,
    int zoneIndex,
    uint32_t timeToActivation)
{
    if(_callbacksEnabled)
    {
        Serial.println("Zone imminent");
        const GameCoordinate position(
            zone.eastMetres,
            zone.northMetres);

        for (IZoneEvent* listener :
            _zoneEventListeners)
        {
            if (listener != nullptr)
            {
                listener->ZoneMoveImminent(
                    position,
                    zoneIndex,
                    timeToActivation);
            }
        }
    }        
}

void ZoneEngine::NotifyZoneStartedMoving(
    const Zone& zone,
    int zoneIndex)
{
    if(_callbacksEnabled)
    {
        Serial.println("Zone started moving");

        const GameCoordinate position(
            zone.eastMetres,
            zone.northMetres);

        for (IZoneEvent* listener :
            _zoneEventListeners)
        {
            if (listener != nullptr)
            {
                listener->ZoneStartedMoving(
                    position,
                    zoneIndex);
            }
        }
    }        
}

void ZoneEngine::NotifyNewZoneActive(
    const Zone& zone,
    int zoneIndex)
{
    if(_callbacksEnabled)
    {
        Serial.println("New zone active");

        const GameCoordinate position(
            zone.eastMetres,
            zone.northMetres);

        for (IZoneEvent* listener :
            _zoneEventListeners)
        {
            if (listener != nullptr)
            {
                listener->NewZoneActive(
                    position,
                    zoneIndex);
            }
        }
    }        
}

void ZoneEngine::Reset()
{
    _lastGameTimeSecond =
        UINT32_MAX;

    _currentZoneIndex =
        -1;

    _imminentZoneIndex =
        -1;

    _zoneTransitionActive =
        false;

    _zoneTransition =
        { -1, -1 };

    _transitionStartMillis =
        0;

    _transitionDurationMillis =
        0;

    _transitionPacer.PacerReset();

    _activeObjects.clear();
    _pickupManager.Reset();
}



float ZoneEngine::GetProgress()
{
    if(_currentZoneIndex > 0)
    {
        return (float) _gamePlan.GetZones().size() / (float)_currentZoneIndex;
    }

    return 0.0f;

}


bool ZoneEngine::InZone(
    const GameCoordinate& position) const
{
    GameCoordinate centre;
    double radius;

    if (!GetCurrentZoneGeometry(
            centre,
            radius))
    {
        return false;
    }

    const double east =
        position.east - centre.east;

    const double north =
        position.north - centre.north;

    return (east * east +
            north * north) <=
        radius * radius;
}



void ZoneEngine::EnableCallbacks(bool enableCallbacks)
{
    _callbacksEnabled = enableCallbacks;
    _pickupManager.EnableCallbacks(enableCallbacks);
}
