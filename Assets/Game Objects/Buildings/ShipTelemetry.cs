using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public class ShipTelemetry : Building {
    public override string title => "Telemetry";
    public override float constructionModifierSpeed => 0.20f;

    protected override void Awake() {
        base.Awake();
        ResearchSingleton.sharedInstance.AddBuildingCount(this);
    }

    public override void Destroy() {
        base.Destroy();
        ResearchSingleton.sharedInstance.RemoveBuildingCount(this);
    }

    protected override void UpdateCompletionPercent(float percent) {

    }

    protected override void CompleteBuilding() {
        ResearchSingleton.sharedInstance.visionRadiusAddiiton = 2;
        Script.Get<BuildingManager>().RecalcluateSightStatuses(transform.position);   // the reveal spreads from the telemetry (#47)

        Script.Get<NotificationPanel>().AddNotification(new NotificationItem("Tower sight increased from 3 to 5!", NotificationType.TaskComplete, transform));
    }

}
