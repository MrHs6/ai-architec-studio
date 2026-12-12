using System.Collections.Generic;

namespace ArchiTec.RevitContracts;

internal static class ProjectInventory
{
    // Curated model categories. The bridge resolves each category against the active project and reports its members.
    internal static readonly Dictionary<string, string> Categories = new()
    {
        ["walls"] = "OST_Walls", ["doors"] = "OST_Doors", ["windows"] = "OST_Windows",
        ["floors"] = "OST_Floors", ["roofs"] = "OST_Roofs", ["ceilings"] = "OST_Ceilings",
        ["columns"] = "OST_Columns", ["structural_columns"] = "OST_StructuralColumns",
        ["structural_framing"] = "OST_StructuralFraming", ["foundations"] = "OST_StructuralFoundation",
        ["stairs"] = "OST_Stairs", ["stair_runs"] = "OST_StairsRuns", ["stair_landings"] = "OST_StairsLandings",
        ["railings"] = "OST_StairsRailing", ["ramps"] = "OST_Ramps", ["curtain_panels"] = "OST_CurtainWallPanels",
        ["curtain_mullions"] = "OST_CurtainWallMullions", ["rooms"] = "OST_Rooms", ["areas"] = "OST_Areas",
        ["furniture"] = "OST_Furniture", ["furniture_systems"] = "OST_FurnitureSystems",
        ["casework"] = "OST_Casework", ["specialty_equipment"] = "OST_SpecialityEquipment",
        ["generic_models"] = "OST_GenericModel", ["planting"] = "OST_Planting", ["parking"] = "OST_Parking",
        ["toposolids"] = "OST_Toposolid", ["site"] = "OST_Site",
        ["ducts"] = "OST_DuctCurves", ["duct_fittings"] = "OST_DuctFitting", ["duct_accessories"] = "OST_DuctAccessory",
        ["air_terminals"] = "OST_DuctTerminal", ["pipes"] = "OST_PipeCurves", ["pipe_fittings"] = "OST_PipeFitting",
        ["pipe_accessories"] = "OST_PipeAccessory", ["plumbing_fixtures"] = "OST_PlumbingFixtures",
        ["mechanical_equipment"] = "OST_MechanicalEquipment", ["sprinklers"] = "OST_Sprinklers",
        ["electrical_equipment"] = "OST_ElectricalEquipment", ["electrical_fixtures"] = "OST_ElectricalFixtures",
        ["lighting_fixtures"] = "OST_LightingFixtures", ["lighting_devices"] = "OST_LightingDevices",
        ["conduits"] = "OST_Conduit", ["conduit_fittings"] = "OST_ConduitFitting", ["cable_trays"] = "OST_CableTray",
        ["cable_tray_fittings"] = "OST_CableTrayFitting", ["fire_alarm_devices"] = "OST_FireAlarmDevices",
        ["communication_devices"] = "OST_CommunicationDevices", ["data_devices"] = "OST_DataDevices",
        ["security_devices"] = "OST_SecurityDevices", ["rebar"] = "OST_Rebar", ["levels"] = "OST_Levels",
        ["grids"] = "OST_Grids", ["title_blocks"] = "OST_TitleBlocks",
        ["detail_components"] = "OST_DetailComponents", ["text_notes"] = "OST_TextNotes",
        ["dimensions"] = "OST_Dimensions", ["room_tags"] = "OST_RoomTags",
        ["revision_clouds"] = "OST_RevisionClouds", ["revit_links"] = "OST_RvtLinks",
        ["imports"] = "OST_ImportObjectStyles", ["assemblies"] = "OST_Assemblies",
        ["model_groups"] = "OST_IOSModelGroups", ["parts"] = "OST_Parts",
        ["structural_connections"] = "OST_StructConnections"
    };
}
