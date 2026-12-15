using DealOrForce.Simulation;
using Godot;

namespace DealOrForce;

// The editor uses the campaign camera, geometry, material, labels and hit test.
// Only the disposable projection is bound here. No playing session is started.
public sealed partial class GlobePresentation
{
    internal ScenarioMapDraft EditorDraft { get; private set; }

    internal void OpenEditorMap(ScenarioMapDraft draft)
    {
        EditorDraft = draft;
        CountrySelectionOnly = true;
        InterfaceHidden = true;
        MouseFilter = MouseFilterEnum.Ignore;
        CloudsShown = false;
        EventPulsesShown = false;
        TradeTrafficShown = false;
        BindCampaign(draft.CreateMapPreview());
        SetFlatMap(SettingsCatalog.Chosen("projection") == "flat");
        FocusOn(40f, 20f, 12.5f);
    }

    internal void RefreshEditorCatalog(ScenarioMapDraft draft)
    {
        var camera = DirectorViewNow;
        EditorDraft = draft;
        BindCampaign(draft.CreateMapPreview());
        FocusOn(camera.Latitude, camera.Longitude, camera.Distance);
        WakeGlobeRendering();
    }

    internal void RefreshEditorBorders()
    {
        if (!_mapApplied || EditorDraft is null) return;
        _campaign.UpdateEditorMap(EditorDraft, _provinceTopology);
        RefreshProvinceControllers();
        WakeGlobeRendering();
    }

    internal int EditorProvinceAt(Vector2 point) =>
        _mapApplied && TryLocate(point, out _, out _, out _, out var province) ? province : 0;

    internal void HighlightEditorProvince(int province)
    {
        if (!_mapApplied || province <= 0) { ClearSelection(); return; }
        var state = EditorDraft.StateAt(province);
        SetSelectionShaderParams(true, state, province);
        SelectedRegionMembers(state);
        WakeGlobeRendering();
    }

    internal void PanEditor(Vector2 motion)
    {
        DragCamera(motion, recordGlide: false);
        WakeGlobeRendering();
    }

    internal void ZoomEditor(Vector2 point, float factor)
    {
        if (_flatMap) PinchZoomFlatMapAt(point, factor);
        else PinchZoomGlobeAt(point, factor);
        WakeGlobeRendering();
    }
}
