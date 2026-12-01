using System;
using System.Collections.Generic;
using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// Directory category stored on each location. The stored values are kept unchanged for existing
    /// data; they are grouped into the search tabs All | Academic | Offices | Facilities (see DestinationTab).
    /// </summary>
    public enum OfficeCategory
    {
        [InspectorName("Unspecified (shown under All only)")]
        Unspecified,
        [InspectorName("Offices/Admin Office")]
        AdminOffice,
        [InspectorName("Academic (College)")]
        College,
        [InspectorName("Offices/Student Services")]
        StudentServices,
        [InspectorName("Facilities")]
        Facility
    }

    /// <summary>Search tabs shown to visitors (besides "All").</summary>
    public enum DestinationTab
    {
        Academic,
        Offices,
        Facilities
    }

    public static class OfficeCategoryNames
    {
        /// <summary>The tab a stored category appears under, or null (Unspecified: shown under All only).</summary>
        public static DestinationTab? TabOf(OfficeCategory category)
        {
            switch (category)
            {
                case OfficeCategory.College: return DestinationTab.Academic;
                case OfficeCategory.AdminOffice:
                case OfficeCategory.StudentServices: return DestinationTab.Offices;
                case OfficeCategory.Facility: return DestinationTab.Facilities;
                default: return null;
            }
        }

        /// <summary>Tab title shown on screen.</summary>
        public static string Display(DestinationTab tab)
        {
            switch (tab)
            {
                case DestinationTab.Academic: return "Academic";
                case DestinationTab.Offices: return "Offices";
                case DestinationTab.Facilities: return "Facilities";
                default: return tab.ToString();
            }
        }
    }

    [Serializable]
    public class LocationInfo
    {
        public string locationName;
        public string openDays = "Monday - Friday";
        public string officeHours = "8:00 AM - 5:00 PM";
        [TextArea(2, 4)]
        public string additionalInfo = "";

        [Header("Directory (Step 14)")]
        [Tooltip("Optional. Exact map node ID of the building entrance this office is reached through (e.g. node_042). Wins over Entrance Landmark. Leave both empty to match a recorded landmark by name instead.")]
        public string nodeId = "";

        [Tooltip("Optional. Exact name of the recorded entrance landmark this office is inside, e.g. \"Administration Building\". " +
                 "The office then gets its own row in the destination list and routes to that entrance. " +
                 "Several offices can share one entrance. Leave empty to match a recorded landmark by name instead.")]
        public string entranceLandmark = "";

        /// <summary>True when this entry points to an entrance landmark (Node ID or Entrance Landmark).</summary>
        public bool HasEntranceLink =>
            !string.IsNullOrWhiteSpace(nodeId) || !string.IsNullOrWhiteSpace(entranceLandmark);

        /// <summary>
        /// True when this entry's entrance link points to this map node: Node ID first, otherwise
        /// Entrance Landmark compared with the node's label (case-insensitive).
        /// </summary>
        public bool IsLinkedTo(CampusNode node)
        {
            if (node == null) return false;
            if (!string.IsNullOrWhiteSpace(nodeId))
                return string.Equals(nodeId.Trim(), node.id?.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(entranceLandmark))
                return string.Equals(entranceLandmark.Trim(), node.label?.Trim(), StringComparison.OrdinalIgnoreCase);
            return false;
        }

        [Tooltip("Category tab this office appears under in the search panel.")]
        public OfficeCategory category = OfficeCategory.Unspecified;

        [Tooltip("Building whose entrance navigation ends at, e.g. \"Administration Building\".")]
        public string building = "";

        [Tooltip("Floor, e.g. \"2nd\" or \"Ground\". \" floor\" is added automatically if missing.")]
        public string floor = "";

        [Tooltip("Room, e.g. \"Room 201\" or \"Window 3\".")]
        public string room = "";

        [Tooltip("Other names people search for, comma-separated, e.g. \"OSA, Student Affairs\".")]
        public string aliases = "";

        [Tooltip("Optional photo of the building entrance, shown on the arrival card. Import the image as Sprite (2D and UI), " +
                 "Max Size 1024, compressed: about 50-150 KB each.")]
        public Sprite entrancePhoto;

        /// <summary>Floor formatted for display ("2nd floor"), or empty.</summary>
        public string FloorDisplay
        {
            get
            {
                if (string.IsNullOrWhiteSpace(floor)) return "";
                string f = floor.Trim();
                return f.IndexOf("floor", StringComparison.OrdinalIgnoreCase) >= 0 ? f : f + " floor";
            }
        }
    }

    /// <summary>Where a QR sign is posted, in words, for the "Where are the QR signs?" list on the scan screen.</summary>
    [Serializable]
    public class SignInfo
    {
        [Tooltip("QR image name of the sign (Reference Image Library name, e.g. BSU_QR_01). Must match the sign's QR Image Name.")]
        public string qrImageName = "";

        [Tooltip("Short name shown in the list, e.g. \"Library\". Empty = the sign's label from the map.")]
        public string displayName = "";

        [TextArea(2, 4)]
        [Tooltip("Where to find it, e.g. \"Left of the Library's main door, at eye level\".")]
        public string description = "";
    }

    [CreateAssetMenu(fileName = "CampusLocationDatabase", menuName = "Campus Navigation/Location Database")]
    public class CampusLocationDatabase : ScriptableObject
    {
        [SerializeField]
        public List<LocationInfo> locations = new List<LocationInfo>();

        [Header("QR signs (shown on the scan screen)")]
        [Tooltip("One entry per QR sign: where it is posted. Signs without an entry are listed with their map label only.")]
        public List<SignInfo> signs = new List<SignInfo>();

        /// <summary>The sign entry for a QR sign node (matched by QR image name, case-insensitive), or null.</summary>
        public SignInfo GetSignInfo(CampusNode signNode)
        {
            if (signNode == null || signs == null || string.IsNullOrWhiteSpace(signNode.qrPayload)) return null;
            string key = signNode.qrPayload.Trim();
            foreach (SignInfo s in signs)
                if (s != null && string.Equals(s.qrImageName?.Trim(), key, StringComparison.OrdinalIgnoreCase))
                    return s;
            return null;
        }

        public LocationInfo GetLocationInfo(string targetName)
        {
            return FindByName(targetName);
        }

        /// <summary>
        /// Details for a recorded landmark's own row (the building entrance itself):
        /// 1. an entry linked to this landmark whose name equals the landmark's name (the building's own entry),
        /// 2. otherwise an entry with no entrance link matched by name.
        /// Office entries linked to this entrance are NOT returned: they get rows of their own (see OfficeEntries).
        /// </summary>
        public LocationInfo GetLocationInfo(CampusNode node)
        {
            if (node == null || locations == null) return null;

            string label = node.label?.Trim();
            foreach (var loc in locations)
            {
                if (loc.HasEntranceLink && loc.IsLinkedTo(node)
                    && string.Equals(loc.locationName?.Trim(), label, StringComparison.OrdinalIgnoreCase))
                {
                    return loc;
                }
            }

            return FindByName(label);
        }

        /// <summary>
        /// True when this linked entry is the landmark's own entry (same name as the landmark), so it is
        /// shown on the landmark's row instead of a row of its own.
        /// </summary>
        public static bool IsLandmarkOwnEntry(LocationInfo loc, CampusNode node)
        {
            return loc != null && node != null
                && string.Equals(loc.locationName?.Trim(), node.label?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Entries that point to an entrance landmark (each becomes its own destination row).</summary>
        public IEnumerable<LocationInfo> OfficeEntries()
        {
            if (locations == null) yield break;
            foreach (var loc in locations)
            {
                if (loc != null && loc.HasEntranceLink && !string.IsNullOrWhiteSpace(loc.locationName))
                    yield return loc;
            }
        }

        /// <summary>Name match among entries WITHOUT an entrance link: exact first, then partial containment.</summary>
        private LocationInfo FindByName(string targetName)
        {
            if (string.IsNullOrEmpty(targetName) || locations == null) return null;

            string cleanTarget = targetName.Trim();

            // 1. Exact match (case-insensitive)
            foreach (var loc in locations)
            {
                if (loc == null || loc.HasEntranceLink) continue;
                if (string.Equals(loc.locationName?.Trim(), cleanTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return loc;
                }
            }

            // 2. Partial containment match (e.g., target "Library 1st floor" matches database "Library")
            foreach (var loc in locations)
            {
                if (loc == null || loc.HasEntranceLink) continue;
                if (!string.IsNullOrEmpty(loc.locationName) &&
                    (cleanTarget.IndexOf(loc.locationName.Trim(), StringComparison.OrdinalIgnoreCase) >= 0 ||
                     loc.locationName.Trim().IndexOf(cleanTarget, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return loc;
                }
            }

            return null;
        }
    }
}
