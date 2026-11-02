using System;
using System.Collections.Generic;
using UnityEngine;

namespace CampusNavigation.Data
{
    /// <summary>
    /// Directory category used by the destination search tabs.
    /// </summary>
    public enum OfficeCategory
    {
        Unspecified,
        AdminOffice,
        College,
        StudentServices,
        Facility
    }

    public static class OfficeCategoryNames
    {
        /// <summary>Human-readable name for a category (used on tabs).</summary>
        public static string Display(OfficeCategory category)
        {
            switch (category)
            {
                case OfficeCategory.AdminOffice: return "Admin Office";
                case OfficeCategory.College: return "College";
                case OfficeCategory.StudentServices: return "Student Services";
                case OfficeCategory.Facility: return "Facility";
                default: return "Other";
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
        [Tooltip("Optional. Exact map node ID of the destination (e.g. node_042). When set, this entry is linked to that node only; otherwise it is matched by name.")]
        public string nodeId = "";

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

    [CreateAssetMenu(fileName = "CampusLocationDatabase", menuName = "Campus Navigation/Location Database")]
    public class CampusLocationDatabase : ScriptableObject
    {
        [SerializeField]
        public List<LocationInfo> locations = new List<LocationInfo>();

        public LocationInfo GetLocationInfo(string targetName)
        {
            return FindByName(targetName, null);
        }

        /// <summary>
        /// Looks up directory info for a map node: exact nodeId link first, then name matching.
        /// Entries linked to a different node ID are never matched by name.
        /// </summary>
        public LocationInfo GetLocationInfo(CampusNode node)
        {
            if (node == null || locations == null) return null;

            if (!string.IsNullOrEmpty(node.id))
            {
                foreach (var loc in locations)
                {
                    if (!string.IsNullOrWhiteSpace(loc.nodeId)
                        && string.Equals(loc.nodeId.Trim(), node.id.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        return loc;
                    }
                }
            }

            return FindByName(node.label, node.id);
        }

        /// <param name="nodeId">When not null, entries linked to another node ID are skipped.</param>
        private LocationInfo FindByName(string targetName, string nodeId)
        {
            if (string.IsNullOrEmpty(targetName) || locations == null) return null;

            string cleanTarget = targetName.Trim();

            // 1. Exact match (case-insensitive)
            foreach (var loc in locations)
            {
                if (IsLinkedToOtherNode(loc, nodeId)) continue;
                if (string.Equals(loc.locationName?.Trim(), cleanTarget, StringComparison.OrdinalIgnoreCase))
                {
                    return loc;
                }
            }

            // 2. Partial containment match (e.g., target "Library 1st floor" matches database "Library")
            foreach (var loc in locations)
            {
                if (IsLinkedToOtherNode(loc, nodeId)) continue;
                if (!string.IsNullOrEmpty(loc.locationName) &&
                    (cleanTarget.IndexOf(loc.locationName.Trim(), StringComparison.OrdinalIgnoreCase) >= 0 ||
                     loc.locationName.Trim().IndexOf(cleanTarget, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    return loc;
                }
            }

            return null;
        }

        private static bool IsLinkedToOtherNode(LocationInfo loc, string nodeId)
        {
            return nodeId != null
                && !string.IsNullOrWhiteSpace(loc.nodeId)
                && !string.Equals(loc.nodeId.Trim(), nodeId.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
