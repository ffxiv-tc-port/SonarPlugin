using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Logging;
using DryIoc;
using DryIoc.FastExpressionCompiler.LightExpression;
using DryIocAttributes;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel.Sheets;
using Sonar.Data;
using Sonar.Data.Rows;
using Sonar.Relays;
using Sonar.Trackers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using TcUiKit;

namespace SonarPlugin.GUI
{
    [ExportMany]
    [SingletonReuse]
    public sealed class SonarTrackerWindow : Window, IDisposable
    {
        private readonly IndexSelectionWidget _indexWidget;

        private WindowSystem Windows { get; }
        private IRelayTracker<HuntRelay> Hunts { get; }
        private IRelayTracker<FateRelay> Fates { get; }

        public SonarTrackerWindow(WindowSystem windows, IRelayTracker<HuntRelay> hunts, IRelayTracker<FateRelay> fates, Container container) : base($"{CheapLoc.Loc.Localize("TrackerWindowTitle", "Sonar Tracker (UNDER DEVELOPMENT!!!)")}###SonarTracker") // TODO
        {
            this._indexWidget = container.Resolve<IndexSelectionWidget>();
            this.Windows = windows;
            this.Hunts = hunts;
            this.Fates = fates;
            this.Windows.AddWindow(this);
        }

        public override void Draw()
        {
            this._indexWidget.DrawBreadcrumb();
            ImGui.Text(string.Format(CheapLoc.Loc.Localize("TrackerIndexKey", "Index key: {0}"), this._indexWidget.IndexKey));
            ImGui.Text(string.Format(CheapLoc.Loc.Localize("TrackerCounts", "Hunts: {0} | Fates: {1}"), this.Hunts.Data.GetIndexStates(this._indexWidget.IndexKey).Count, this.Fates.Data.GetIndexStates(this._indexWidget.IndexKey).Count));
            ImGui.Spacing();
            ImGui.Text(CheapLoc.Loc.Localize("TrackerCongratulations", "Congratulations finding this!"));
            if (TcUi.InfoMarker())
            {
                using var tip = TcUi.BeginTooltip();
                ImGui.TextUnformatted(CheapLoc.Loc.Localize("TrackerUnderDevelopment", "Right now there's nothing useful in this window but I'll be working on this next release. In the meantime enjoy the filtering selector and hunt/fates counts"));
            }
        }

        public void Dispose()
        {
            this.Windows.RemoveWindow(this);
        }
    }
}
