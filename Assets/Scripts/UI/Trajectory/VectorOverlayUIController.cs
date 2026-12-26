public class VectorOverlayUIController
{
    private readonly UIReferences.Trajectory refs;
    private readonly NBodyVectorOverlayController vectorOverlayController;

    private ToggleButton overlayStyle;

    public VectorOverlayUIController(UIReferences.Trajectory refs, NBodyVectorOverlayController vectorOverlayController)
    {
        this.refs = refs;
        this.vectorOverlayController = vectorOverlayController;
    }

    public void Initialize()
    {
        if (refs.toggleOptionsPanel)
            overlayStyle = refs.toggleOptionsPanel.GetComponentInChildren<ToggleButton>(true);

        RefreshLabel();
    }

    public void Toggle()
    {
        if (vectorOverlayController == null)
            return;

        vectorOverlayController.ToggleFromUI();
        RefreshLabel();
    }

    public void Apply(CameraMode mode)
    {
        bool isFreeCam = mode == CameraMode.Free;

        if (refs.vectorToggleButton != null)
            refs.vectorToggleButton.gameObject.SetActive(!isFreeCam);

        RefreshLabel();
    }

    public void RefreshLabel()
    {
        bool vectorsVisible = vectorOverlayController && vectorOverlayController.showVectors;
        // Vectors start hidden, so their default tint corresponds to the other overlays being visible.
        if (overlayStyle) overlayStyle.ApplyOverlayTint(refs.vectorToggleButton, !vectorsVisible);

        if (refs.vectorToggleButtonText == null)
            return;

        refs.vectorToggleButtonText.text = vectorsVisible ? "Hide Vectors" : "Show Vectors";
    }
}