using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

internal sealed partial class GroundTrackMap
{
    private sealed partial class FleetOperations
    {
        private RectTransform altitudeCard;
        private TMP_Text altitudeTitle, altitudeNote, altitudeStatus;
        private TMP_InputField altitudeInput;
        private Button targetApogee, targetPerigee, findBurn;
        private FleetAltitudeTarget altitudeSearch;
        private bool aimHigh;

        private void BuildAltitudeCard()
        {
            altitudeCard = Box(nodeBar, "Altitude target", 0, 0, 6000, 4000);
            altitudeCard.gameObject.AddComponent<Image>().color = new Color32(1, 8, 16, 184);
            var card = Box(altitudeCard, "Target", 0, 196, 730, 316);
            card.gameObject.AddComponent<Image>().color = new Color32(7, 27, 43, 255);
            altitudeTitle = Label("", -334, 114, 668, 24, card);
            altitudeTitle.color = Accent;
            altitudeNote = Label("", -334, 72, 668, 18, card);
            altitudeNote.color = Muted;

            Button Choice(string title, int x, int y, int width, UnityEngine.Events.UnityAction action)
            {
                var b = map.Button(title, x, y, width, action, card).GetComponentInParent<Button>();
                b.navigation = new Navigation { mode = Navigation.Mode.None };
                return b;
            }

            targetApogee = Choice("Apogee", -252, 9, 164, () => SelectApsis(true));
            targetPerigee = Choice("Perigee", -78, 9, 164, () => SelectApsis(false));
            var field = Box(card, "Target altitude input", 155, 9, 226, 52);
            var bg = field.gameObject.AddComponent<Image>();
            bg.color = Idle;
            var area = Box(field, "Viewport", 0, 0, 210, 48);
            area.gameObject.AddComponent<RectMask2D>();
            altitudeInput = CreateInput(field, area, bg, Text(area, "", 0, 0, 210, 21));
            altitudeInput.characterLimit = 16;
            altitudeInput.onFocusSelectAll = true;
            altitudeInput.onSubmit.AddListener(_ => FindAltitudeBurn());
            altitudeInput.onValueChanged.AddListener(_ => altitudeStatus.text = "");
            Label("km", 282, 9, 52, 20, card);
            altitudeStatus = Label("", -334, -46, 668, 18, card);
            Choice("Cancel", -240, -107, 188, CloseAltitude);
            findBurn = Choice("Find delta-v", 203, -107, 262, FindAltitudeBurn);
            findBurn.image.color = Active;
            altitudeCard.gameObject.SetActive(false);
        }

        private void OpenAltitude()
        {
            altitudeCard.gameObject.SetActive(true);
            altitudeTitle.text = $"{focusedResult.Body.name}    /    {nodeDraft.Direction.ToDisplayName()} burn";
            altitudeNote.text = recipients.Length == 1 ? "Solve for the altitude immediately after this burn." :
                $"Solve for this satellite. All {recipients.Length} will use its delta-v. Check each orbit in review.";
            SelectApsis(nodeDraft.Direction == BurnType.Prograde);
            altitudeInput.ActivateInputField();
        }

        private void SelectApsis(bool apogee)
        {
            aimHigh = apogee;
            targetApogee.image.color = apogee ? Active : Idle;
            targetPerigee.image.color = apogee ? Idle : Active;
            var orbit = PostBurnOrbit(focusedResult.Node);
            var earth = Ctx.BodyService.CentralBody;
            double km = ((apogee ? orbit.apogeeRadius : orbit.perigeeRadius) - earth.radius) * SimulationUnits.KilometersPerUnit;
            altitudeInput.SetTextWithoutNotify(orbit.isValid && km > 0 ? km.ToString("0.###", CultureInfo.InvariantCulture) : "");
            altitudeStatus.text = "";
        }

        private void Searching(bool busy)
        {
            targetApogee.interactable = targetPerigee.interactable = altitudeInput.interactable = findBurn.interactable = !busy;
            if (!busy) altitudeSearch = null;
        }

        private void CloseAltitude()
        {
            Searching(false);
            altitudeCard.gameObject.SetActive(false);
        }

        private void FindAltitudeBurn()
        {
            if (altitudeSearch != null || !altitudeCard.gameObject.activeSelf) return;
            double.TryParse(altitudeInput.text, NumberStyles.Float, CultureInfo.InvariantCulture, out var km);
            altitudeSearch = new FleetAltitudeTarget(nodeDraft, focusedResult, aimHigh, km);
            Searching(true);
            altitudeStatus.color = Muted;
            altitudeStatus.text = "Checking burn duration and fuel...";
            TickAltitude();
        }

        private void TickAltitude()
        {
            if (altitudeSearch == null) return;
            double deadline = Time.realtimeSinceStartupAsDouble + .003;
            while (!altitudeSearch.Step(Ctx))
                if (Time.realtimeSinceStartupAsDouble >= deadline) return;
            if (altitudeSearch.Error != null)
            {
                altitudeStatus.color = Coral;
                altitudeStatus.text = altitudeSearch.Error;
                Searching(false);
                return;
            }
            var solved = altitudeSearch;
            CloseAltitude();
            EventSystem.current?.SetSelectedGameObject(null);
            nodeDraft = solved.Draft;
            nodeChanged = true;
            angles = fine[1] = false;
            SetFocusResult(solved.Result, recenter: true);
        }
    }
}
