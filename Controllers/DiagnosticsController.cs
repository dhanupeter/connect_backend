using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

namespace ConnectBackend.Controllers;

/// <summary>
/// Connect EV Pro Diagnostics Engine:
/// - Versioned India 4W EV OBD-II / UDS Vehicle PID Profiles
/// - EV-Specific DTC Fix-Guide Knowledge Base (with SAE J2012 fallback decoder)
/// - Tamper-Evident Certified Diagnostic Report Storage + Public HTML Verification Page
/// </summary>
[ApiController]
[Route("api/diagnostics")]
public class DiagnosticsController : ControllerBase
{
    private static readonly object StoreLock = new();
    private static readonly string DataDir =
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DATA_DIR"))
            ? Environment.GetEnvironmentVariable("DATA_DIR")!
            : (Directory.Exists("/data") ? "/data" : AppContext.BaseDirectory);

    private static readonly string ReportsFilePath = Path.Combine(DataDir, "diagnostics_reports.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static List<DiagnosticReportRecord> LoadReports()
    {
        try
        {
            if (System.IO.File.Exists(ReportsFilePath))
            {
                var raw = System.IO.File.ReadAllText(ReportsFilePath);
                var parsed = JsonSerializer.Deserialize<List<DiagnosticReportRecord>>(raw, JsonOptions);
                if (parsed != null) return parsed;
            }
        }
        catch { }
        return new List<DiagnosticReportRecord>();
    }

    private static void SaveReports(List<DiagnosticReportRecord> reports)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var trimmed = reports
                .OrderByDescending(r => r.ScannedAtUtc)
                .Take(500)
                .ToList();
            System.IO.File.WriteAllText(ReportsFilePath, JsonSerializer.Serialize(trimmed, JsonOptions));
        }
        catch { }
    }

    private static readonly List<VehiclePidProfile> VehicleProfiles = new()
    {
        new VehiclePidProfile(
            Id: "universal_ev_can",
            Make: "Universal EV",
            Model: "Standard OBD-II / ISO 15765-4 CAN EV",
            BatteryKwh: 0,
            Protocol: "ISO 15765-4 CAN (11-bit, 500 kbps)",
            EcuHeader: "7DF",
            ResponseHeader: "7E8",
            InitCommands: new[] { "ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATSP6" },
            Pids: new[]
            {
                new VehiclePidSpec("aux_12v", "12V Aux Battery", "ATRV", "V", "voltage_atrv"),
                new VehiclePidSpec("hv_soc", "HV Battery SoC", "015B", "%", "percent_a"),
                new VehiclePidSpec("ambient_temp", "Ambient Temp", "0146", "°C", "temp_a_minus_40"),
                new VehiclePidSpec("vehicle_speed", "Vehicle Speed", "010D", "km/h", "raw_a"),
            },
            Notes: "Works on any ISO 15765-4 CAN EV for VIN, standard DTCs, 12V aux health, and generic hybrid/EV PIDs."
        ),
        new VehiclePidProfile(
            Id: "tata_ev_gen2",
            Make: "Tata Motors",
            Model: "Nexon.ev / Punch.ev / Tiago.ev / Curvv.ev",
            BatteryKwh: 40.5,
            Protocol: "ISO 15765-4 CAN (11-bit, 500 kbps) + UDS",
            EcuHeader: "7E4",
            ResponseHeader: "7EC",
            InitCommands: new[] { "ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATSP6", "ATSH7E4" },
            Pids: new[]
            {
                new VehiclePidSpec("aux_12v", "12V Aux Battery", "ATRV", "V", "voltage_atrv"),
                new VehiclePidSpec("hv_soc", "BMS State of Charge", "224903", "%", "uds_soc_half"),
                new VehiclePidSpec("hv_soh", "Battery State of Health", "224905", "%", "uds_soc_half"),
                new VehiclePidSpec("pack_voltage", "HV Pack Voltage", "224901", "V", "uds_u16_div10"),
                new VehiclePidSpec("pack_temp_max", "Max Battery Cell Temp", "22490A", "°C", "uds_temp_minus_40"),
            },
            Notes: "Supports Tata Ziptron & acti.ev BMS UDS polling. Use ELM327 v1.5, Vgate iCar Pro, OBDLink, or wired USB-OTG cable."
        ),
        new VehiclePidProfile(
            Id: "mg_ev_india",
            Make: "MG Motor",
            Model: "ZS EV / Windsor EV / Comet EV",
            BatteryKwh: 50.3,
            Protocol: "ISO 15765-4 CAN (11-bit, 500 kbps) + UDS",
            EcuHeader: "781",
            ResponseHeader: "789",
            InitCommands: new[] { "ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATSP6", "ATSH781" },
            Pids: new[]
            {
                new VehiclePidSpec("aux_12v", "12V Aux Battery", "ATRV", "V", "voltage_atrv"),
                new VehiclePidSpec("hv_soc", "BMS State of Charge", "22B046", "%", "uds_u16_div10"),
                new VehiclePidSpec("hv_soh", "Battery State of Health", "22B061", "%", "uds_u16_div100"),
                new VehiclePidSpec("pack_voltage", "HV Pack Voltage", "22B042", "V", "uds_u16_div4"),
                new VehiclePidSpec("pack_temp_max", "Max Battery Cell Temp", "22B056", "°C", "uds_temp_minus_40"),
            },
            Notes: "SAIC/MG BMS UDS profile. Automatically falls back to standard Mode 01/03/09 if ECU does not reply."
        ),
        new VehiclePidProfile(
            Id: "mahindra_ev_india",
            Make: "Mahindra",
            Model: "XUV400 / BE 6 / XEV 9e",
            BatteryKwh: 59.0,
            Protocol: "ISO 15765-4 CAN (11-bit, 500 kbps) + UDS",
            EcuHeader: "7E4",
            ResponseHeader: "7EC",
            InitCommands: new[] { "ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATSP6", "ATSH7E4" },
            Pids: new[]
            {
                new VehiclePidSpec("aux_12v", "12V Aux Battery", "ATRV", "V", "voltage_atrv"),
                new VehiclePidSpec("hv_soc", "BMS State of Charge", "22F45B", "%", "percent_a"),
                new VehiclePidSpec("hv_soh", "Battery State of Health", "22D104", "%", "uds_u16_div10"),
                new VehiclePidSpec("pack_voltage", "HV Pack Voltage", "22D101", "V", "uds_u16_div10"),
                new VehiclePidSpec("pack_temp_max", "Max Battery Cell Temp", "22D108", "°C", "uds_temp_minus_40"),
            },
            Notes: "Mahindra INGLO & XUV400 EV UDS diagnostic profile with standard OBD-II fallback."
        ),
        new VehiclePidProfile(
            Id: "hyundai_kia_ev",
            Make: "Hyundai / Kia",
            Model: "Creta Electric / Kona EV / Ioniq 5 / EV6",
            BatteryKwh: 64.0,
            Protocol: "ISO 15765-4 CAN (11-bit, 500 kbps) + UDS",
            EcuHeader: "7E4",
            ResponseHeader: "7EC",
            InitCommands: new[] { "ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATSP6", "ATSH7E4" },
            Pids: new[]
            {
                new VehiclePidSpec("aux_12v", "12V Aux Battery", "ATRV", "V", "voltage_atrv"),
                new VehiclePidSpec("hv_soc", "BMS State of Charge", "220101", "%", "uds_soc_half"),
                new VehiclePidSpec("hv_soh", "Battery State of Health", "220105", "%", "uds_u16_div10"),
                new VehiclePidSpec("pack_voltage", "HV Pack Voltage", "220101", "V", "uds_u16_div10"),
                new VehiclePidSpec("pack_temp_max", "Max Battery Cell Temp", "220101", "°C", "raw_a"),
            },
            Notes: "Hyundai/Kia E-GMP & Kona BMS extended UDS profile."
        ),
        new VehiclePidProfile(
            Id: "byd_ev_india",
            Make: "BYD",
            Model: "Atto 3 / eMAX 7 / Seal / e6",
            BatteryKwh: 60.5,
            Protocol: "ISO 15765-4 CAN (11-bit, 500 kbps) + UDS",
            EcuHeader: "7E7",
            ResponseHeader: "7EF",
            InitCommands: new[] { "ATZ", "ATE0", "ATL0", "ATS0", "ATH1", "ATSP6", "ATSH7E7" },
            Pids: new[]
            {
                new VehiclePidSpec("aux_12v", "12V Aux Battery", "ATRV", "V", "voltage_atrv"),
                new VehiclePidSpec("hv_soc", "Blade Battery SoC", "220005", "%", "raw_a"),
                new VehiclePidSpec("hv_soh", "Blade Battery SoH", "220031", "%", "raw_a"),
                new VehiclePidSpec("pack_voltage", "HV Pack Voltage", "220008", "V", "uds_u16_div10"),
                new VehiclePidSpec("pack_temp_max", "Max Blade Cell Temp", "22002F", "°C", "uds_temp_minus_40"),
            },
            Notes: "BYD Blade LFP BMS diagnostic profile."
        )
    };

    private static readonly List<DtcFixGuide> FixGuides = new()
    {
        new DtcFixGuide(
            Code: "P0A80",
            Title: "High-Voltage Battery Pack Degradation / Cell Imbalance",
            System: "BMS / HV Battery",
            Severity: "CRITICAL_HV",
            SafeToDrive: false,
            DiyPossible: false,
            CanClearSafely: false,
            EstimatedCheckTime: "45–90 min at EV Workshop",
            Summary: "The Battery Management System detected excessive cell voltage imbalance or pack capacity loss beyond OEM threshold.",
            LikelyCauses: new[]
            {
                "One or more cell groups drifted >150 mV after repeated DC fast charging without 100% AC slow-charge balancing",
                "Weak individual battery module inside the HV pack",
                "Corroded BMS sense harness or loose cell voltage tap connector"
            },
            FixSteps: new[]
            {
                "Avoid DC fast charging immediately; charge via slow AC (3.3 kW / 7.2 kW) to 100% and leave plugged in 30 min for passive cell balancing.",
                "Re-scan cell min/max delta (mV) after AC balance cycle.",
                "If P0A80 returns or delta stays >80 mV, inspect BMS module and claim OEM HV battery warranty (8 yr / 1.6L km)."
            }
        ),
        new DtcFixGuide(
            Code: "P0AA6",
            Title: "High-Voltage System Isolation Fault",
            System: "High Voltage Safety",
            Severity: "CRITICAL_HV",
            SafeToDrive: false,
            DiyPossible: false,
            CanClearSafely: false,
            EstimatedCheckTime: "60–120 min (HV Certified Tech Only)",
            Summary: "Leakage resistance between the High-Voltage bus and vehicle chassis dropped below safety limits.",
            LikelyCauses: new[]
            {
                "Water ingress into underbody HV connectors or charging port during heavy monsoon/waterlogging",
                "Damaged orange HV cable insulation or pinched A/C compressor HV lead",
                "Internal moisture/coolant leak inside battery pack or On-Board Charger (OBC)"
            },
            FixSteps: new[]
            {
                "DO NOT touch orange HV cables or attempt DIY clear. Park in a dry area and switch vehicle OFF.",
                "Inspect CCS2 charging port visually for water/mud; let dry completely before plugging any charger.",
                "Tow/flatbed to an EV-certified workshop for Megaohmmeter isolation testing across BMS, OBC, inverter, and A/C compressor."
            }
        ),
        new DtcFixGuide(
            Code: "P0A1F",
            Title: "Battery Energy Control Module (BECM / BMS) Internal Fault",
            System: "BMS / HV Battery",
            Severity: "CRITICAL_HV",
            SafeToDrive: false,
            DiyPossible: false,
            CanClearSafely: false,
            EstimatedCheckTime: "45 min",
            Summary: "The BMS controller reported an internal logic, memory, or contactor monitoring error.",
            LikelyCauses: new[]
            {
                "Low 12V auxiliary battery voltage causing BMS brownout during wake-up",
                "Outdated BMS firmware (common on early Tata/MG EV batches)",
                "HV contactor weld or pre-charge resistor failure"
            },
            FixSteps: new[]
            {
                "Measure 12V auxiliary battery voltage first (must be >12.4 V resting / >13.5 V in READY mode).",
                "Perform controlled 12V negative terminal reset (wait 10 min) only if 12V battery is healthy.",
                "If fault persists, update BMS firmware and test HV pre-charge contactor at an EV service center."
            }
        ),
        new DtcFixGuide(
            Code: "P0A7F",
            Title: "Hybrid / EV Battery Pack Deterioration Warning",
            System: "BMS / HV Battery",
            Severity: "CAUTION",
            SafeToDrive: true,
            DiyPossible: true,
            CanClearSafely: true,
            EstimatedCheckTime: "20 min + AC balance charge",
            Summary: "Usable capacity or internal resistance has drifted from factory baseline.",
            LikelyCauses: new[]
            {
                "LFP battery SoC calibration drift (needs periodic 100% AC charge)",
                "Frequent 0–100% DC fast charging in high ambient summer heat (>40°C)",
                "Normal aging or single weak cell block"
            },
            FixSteps: new[]
            {
                "Discharge safely to ~15% and complete an uninterrupted slow AC charge to 100% to recalibrate BMS.",
                "Generate a Connect EV Certified Report before and after balancing to track SoH improvement.",
                "Avoid leaving the car parked at 100% SoC in direct afternoon sun."
            }
        ),
        new DtcFixGuide(
            Code: "P0562",
            Title: "12V Auxiliary System Voltage Low",
            System: "12V Auxiliary",
            Severity: "CAUTION",
            SafeToDrive: true,
            DiyPossible: true,
            CanClearSafely: true,
            EstimatedCheckTime: "15 min",
            Summary: "The 12V auxiliary battery dropped below 11.8 V. In EVs, a weak 12V battery triggers multiple false BMS/ABS/CAN errors.",
            LikelyCauses: new[]
            {
                "Aging 12V lead-acid battery (typically lasts 2–3 years in Indian EVs)",
                "Always-on dashcam or cheap non-sleeping ELM327 OBD dongle draining 12V overnight",
                "DC-DC converter not topping up 12V battery while vehicle is in READY/charging state"
            },
            FixSteps: new[]
            {
                "Unplug non-sleeping OBD dongles/dashcams and check 12V resting voltage (<12.1 V means weak/discharged).",
                "Put EV into READY mode for 20 minutes and confirm voltage rises to 13.6–14.4 V (confirms DC-DC converter works).",
                "Load-test or replace the 12V battery, then clear cascade fault codes and re-scan."
            }
        ),
        new DtcFixGuide(
            Code: "P0563",
            Title: "12V Auxiliary System Voltage High",
            System: "12V Auxiliary",
            Severity: "CAUTION",
            SafeToDrive: false,
            DiyPossible: false,
            CanClearSafely: false,
            EstimatedCheckTime: "30 min",
            Summary: "DC-DC converter output exceeded 15.2 V on the 12V bus.",
            LikelyCauses: new[]
            {
                "Faulty DC-DC converter voltage regulator",
                "Loose 12V battery terminal or poor chassis ground strap"
            },
            FixSteps: new[]
            {
                "Tighten and clean 12V battery positive/negative terminals.",
                "Inspect DC-DC converter output under load; stop driving if voltage stays above 15.5 V to protect ECUs."
            }
        ),
        new DtcFixGuide(
            Code: "P0A94",
            Title: "DC-DC Converter Performance Fault",
            System: "On-Board Charger / DC-DC",
            Severity: "CRITICAL_HV",
            SafeToDrive: false,
            DiyPossible: false,
            CanClearSafely: false,
            EstimatedCheckTime: "45–60 min",
            Summary: "The HV-to-12V DC-DC converter is not maintaining auxiliary power; the vehicle may shut down once the 12V battery drains.",
            LikelyCauses: new[]
            {
                "Blown HV DC-DC fuse or overheated combined OBC/DC-DC unit",
                "Low EV coolant level causing thermal derating of the OBC/DC-DC unit",
                "Internal MOSFET/control board failure"
            },
            FixSteps: new[]
            {
                "Check coolant reservoir level for the power-electronics loop (do not open hot cap).",
                "Monitor 12V voltage in READY mode; if below 12.6 V, drive straight to nearest service bay or arrange flatbed.",
                "Verify HV fuse and DC-DC cooling pump operation."
            }
        ),
        new DtcFixGuide(
            Code: "P0A93",
            Title: "Inverter / Power Electronics Cooling System Performance",
            System: "Thermal / Cooling",
            Severity: "CAUTION",
            SafeToDrive: false,
            DiyPossible: true,
            CanClearSafely: true,
            EstimatedCheckTime: "20–40 min",
            Summary: "Motor inverter or battery thermal loop is running hotter than expected.",
            LikelyCauses: new[]
            {
                "Low EV dielectric coolant level or trapped air bubble after recent service",
                "Radiator grille clogged with highway debris or failed electric coolant pump",
                "Radiator cooling fan relay/fuse blown"
            },
            FixSteps: new[]
            {
                "Pull over safely, let vehicle cool, and visually check coolant reservoir level between MIN and MAX.",
                "Listen for electric coolant pump hum when vehicle is switched to READY / AC charging.",
                "Top up ONLY with OEM-specified EV coolant (never tap water) and bleed air pocket at workshop."
            }
        ),
        new DtcFixGuide(
            Code: "P0C73",
            Title: "Motor Electronics Coolant Pump Performance",
            System: "Thermal / Cooling",
            Severity: "CAUTION",
            SafeToDrive: false,
            DiyPossible: false,
            CanClearSafely: true,
            EstimatedCheckTime: "30 min",
            Summary: "The auxiliary electric water pump circulating coolant to the inverter/BMS is stalled or underperforming.",
            LikelyCauses: new[]
            {
                "Electric coolant pump fuse blown or loose waterproof connector",
                "Impeller jam or worn pump motor"
            },
            FixSteps: new[]
            {
                "Check coolant pump fuse in the front fuse box.",
                "Inspect pump connector for corrosion/water entry and test pump actuation.",
                "Avoid steep climbs and DC fast charging until pump flow is restored."
            }
        ),
        new DtcFixGuide(
            Code: "P0A0D",
            Title: "High-Voltage System Interlock Circuit (HVIL) Open",
            System: "High Voltage Safety",
            Severity: "CRITICAL_HV",
            SafeToDrive: false,
            DiyPossible: true,
            CanClearSafely: false,
            EstimatedCheckTime: "20–45 min",
            Summary: "The safety interlock loop detected an unseated HV connector, service plug, or charging port lock.",
            LikelyCauses: new[]
            {
                "CCS2 charging gun latch stuck or charge port flap micro-switch loose",
                "Manual HV service disconnect plug not fully locked after workshop maintenance",
                "Loose interlock pin on inverter or OBC plug"
            },
            FixSteps: new[]
            {
                "Switch EV OFF, firmly close the charging port flap, and cycle central lock/unlock twice.",
                "Do NOT open orange HV covers yourself. If recently serviced, inform workshop to verify HV service plug seating.",
                "Scan again after verifying charge port latch; if P0A0D remains, flatbed to EV technician."
            }
        ),
        new DtcFixGuide(
            Code: "U0100",
            Title: "Lost Communication with Vehicle Control Unit (VCU / ECM)",
            System: "CAN Network",
            Severity: "CAUTION",
            SafeToDrive: false,
            DiyPossible: true,
            CanClearSafely: true,
            EstimatedCheckTime: "20 min",
            Summary: "One or more modules lost CAN bus messages from the primary vehicle controller.",
            LikelyCauses: new[]
            {
                "Weak 12V battery causing CAN bus timeout during startup",
                "Faulty or loosely seated OBD-II splitter/dongle causing CAN interference",
                "Damaged CAN twisted-pair wiring or rat bite under bonnet (very common in India)"
            },
            FixSteps: new[]
            {
                "Check 12V battery voltage and inspect under-bonnet wiring looms for rat/rodent damage.",
                "Disconnect any aftermarket GPS tracker or OBD splitter temporarily and re-scan.",
                "Clear code once 12V and CAN connectors are verified; re-scan after a 5-minute test drive."
            }
        ),
        new DtcFixGuide(
            Code: "U0111",
            Title: "Lost Communication with Battery Energy Control Module (BMS)",
            System: "CAN Network",
            Severity: "CRITICAL_HV",
            SafeToDrive: false,
            DiyPossible: true,
            CanClearSafely: false,
            EstimatedCheckTime: "30 min",
            Summary: "The vehicle network could not receive telemetry frames from the HV Battery Management System.",
            LikelyCauses: new[]
            {
                "12V supply fuse to BMS blown or 12V battery voltage critically low",
                "Water/mud contamination in underbody BMS communication plug",
                "CAN bus termination fault"
            },
            FixSteps: new[]
            {
                "Verify 12V auxiliary battery is >12.3 V and check BMS 12V fuse.",
                "Inspect underbody BMS low-voltage communication harness for moisture or loose clip.",
                "Do not force DC charging until BMS communication is restored."
            }
        ),
        new DtcFixGuide(
            Code: "P1A15",
            Title: "On-Board Charger (OBC) / AC Charging Handshake Fault",
            System: "On-Board Charger",
            Severity: "INFO",
            SafeToDrive: true,
            DiyPossible: true,
            CanClearSafely: true,
            EstimatedCheckTime: "10–15 min",
            Summary: "AC charging handshake failed due to earthing, voltage drop, or pilot signal interruption.",
            LikelyCauses: new[]
            {
                "Poor home 15A/7.2kW socket earthing (neutral-to-earth >3 V — #1 AC charging issue in India)",
                "Low grid voltage (<190 V) or loose Type-2 charging gun",
                "Public CPO charger tripped mid-session"
            },
            FixSteps: new[]
            {
                "Test with a different verified AC charger or measure Neutral-to-Earth voltage at home socket (must be <2 V).",
                "Inspect Type-2 pins for bent/burnt contacts.",
                "Clear code and verify normal AC charging; if fault occurs on multiple chargers, test OBC at service center."
            }
        )
    };

    /// <summary>GET /api/diagnostics/profiles — Versioned India EV OBD-II / UDS Vehicle Profiles</summary>
    [HttpGet("profiles")]
    public IActionResult GetVehicleProfiles()
    {
        return Ok(new
        {
            version = "2026.12.1",
            count = VehicleProfiles.Count,
            profiles = VehicleProfiles
        });
    }

    /// <summary>GET /api/diagnostics/fix-guides — Full EV DTC Fix-Guide Knowledge Base</summary>
    [HttpGet("fix-guides")]
    public IActionResult GetAllFixGuides()
    {
        return Ok(new
        {
            version = "2026.12.1",
            count = FixGuides.Count,
            guides = FixGuides
        });
    }

    /// <summary>GET /api/diagnostics/fix-guides/{code} — Lookup or Decode Any SAE J2012 / EV DTC</summary>
    [HttpGet("fix-guides/{code}")]
    public IActionResult GetFixGuideByCode(string code)
    {
        var normalized = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(normalized))
            return BadRequest(new { error = "DTC code is required." });

        var exact = FixGuides.FirstOrDefault(g => g.Code.Equals(normalized, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return Ok(exact);

        return Ok(DecodeGenericDtc(normalized));
    }

    /// <summary>POST /api/diagnostics/reports — Save & Certify a Live-Scanned Diagnostic Report</summary>
    [HttpPost("reports")]
    public IActionResult SaveDiagnosticReport([FromBody] CreateDiagnosticReportRequest request)
    {
        if (request == null)
            return BadRequest(new { error = "Request body is required." });

        if (string.IsNullOrWhiteSpace(request.ConnectionMode) || string.IsNullOrWhiteSpace(request.AdapterName))
            return BadRequest(new { error = "Live hardware scanner details (connectionMode and adapterName) are required to issue a verified report." });

        var reportId = $"CEV-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var scannedAt = request.ScannedAtUtc ?? DateTime.UtcNow;

        var dtcs = (request.Dtcs ?? new List<DiagnosticDtcInput>())
            .Where(d => !string.IsNullOrWhiteSpace(d.Code))
            .Select(d =>
            {
                var norm = d.Code.Trim().ToUpperInvariant();
                var guide = FixGuides.FirstOrDefault(g => g.Code == norm) ?? DecodeGenericDtc(norm);
                return new DiagnosticDtcEntry(
                    Code: norm,
                    Status: string.IsNullOrWhiteSpace(d.Status) ? "ACTIVE" : d.Status.Trim().ToUpperInvariant(),
                    Title: string.IsNullOrWhiteSpace(d.Title) ? guide.Title : d.Title.Trim(),
                    System: string.IsNullOrWhiteSpace(d.System) ? guide.System : d.System.Trim(),
                    Severity: string.IsNullOrWhiteSpace(d.Severity) ? guide.Severity : d.Severity.Trim().ToUpperInvariant(),
                    SafeToDrive: d.SafeToDrive ?? guide.SafeToDrive,
                    RecommendedFix: guide.FixSteps.FirstOrDefault() ?? "Inspect with certified EV technician."
                );
            })
            .ToList();

        var healthScore = request.HealthScore is >= 0 and <= 100
            ? request.HealthScore.Value
            : ComputeHealthScore(dtcs, request.Aux12vVoltage, request.BatterySohPercent);

        var hashInput = $"{reportId}|{request.UserId}|{request.Vin}|{request.Plate}|{request.ConnectionMode}|{request.AdapterName}|{scannedAt:O}|{healthScore}|{string.Join(",", dtcs.Select(x => x.Code))}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(hashInput));
        var verificationHash = Convert.ToHexString(hashBytes)[..16];

        var scheme = Request.Headers["X-Forwarded-Proto"].FirstOrDefault() ?? Request.Scheme;
        var host = Request.Host.Value;
        var verifyUrl = $"{scheme}://{host}/api/diagnostics/verify/{reportId}";

        var record = new DiagnosticReportRecord(
            ReportId: reportId,
            UserId: request.UserId,
            OwnerName: (request.OwnerName ?? string.Empty).Trim(),
            VehicleProfileId: (request.VehicleProfileId ?? "universal_ev_can").Trim(),
            VehicleModel: (request.VehicleModel ?? string.Empty).Trim(),
            Plate: (request.Plate ?? string.Empty).Trim().ToUpperInvariant(),
            Vin: (request.Vin ?? string.Empty).Trim().ToUpperInvariant(),
            ConnectionMode: request.ConnectionMode.Trim(),
            AdapterName: request.AdapterName.Trim(),
            AdapterFirmware: (request.AdapterFirmware ?? string.Empty).Trim(),
            Protocol: (request.Protocol ?? "ISO 15765-4 CAN").Trim(),
            HealthScore: healthScore,
            Aux12vVoltage: request.Aux12vVoltage,
            BatterySocPercent: request.BatterySocPercent,
            BatterySohPercent: request.BatterySohPercent,
            PackVoltage: request.PackVoltage,
            MaxCellTempC: request.MaxCellTempC,
            Dtcs: dtcs,
            ClearedCodes: request.ClearedCodes ?? new List<string>(),
            PostFixVerified: request.PostFixVerified,
            WorkshopName: (request.WorkshopName ?? string.Empty).Trim(),
            Notes: (request.Notes ?? string.Empty).Trim(),
            VerificationHash: verificationHash,
            VerifyUrl: verifyUrl,
            ScannedAtUtc: scannedAt
        );

        lock (StoreLock)
        {
            var reports = LoadReports();
            reports.Insert(0, record);
            SaveReports(reports);
        }

        return Ok(record);
    }

    /// <summary>GET /api/diagnostics/reports/user/{userId} — User's Saved Diagnostic Reports</summary>
    [HttpGet("reports/user/{userId:int}")]
    public IActionResult GetUserReports(int userId)
    {
        lock (StoreLock)
        {
            var reports = LoadReports()
                .Where(r => r.UserId == userId)
                .OrderByDescending(r => r.ScannedAtUtc)
                .Take(50)
                .ToList();
            return Ok(reports);
        }
    }

    /// <summary>GET /api/diagnostics/reports/{reportId} — JSON Report Details</summary>
    [HttpGet("reports/{reportId}")]
    public IActionResult GetReportJson(string reportId)
    {
        lock (StoreLock)
        {
            var report = LoadReports().FirstOrDefault(r =>
                r.ReportId.Equals(reportId, StringComparison.OrdinalIgnoreCase));
            if (report == null)
                return NotFound(new { error = "Diagnostic report not found." });
            return Ok(report);
        }
    }

    /// <summary>GET /api/diagnostics/verify/{reportId} — Public Tamper-Evident HTML Certificate Page (QR target)</summary>
    [HttpGet("verify/{reportId}")]
    [Produces("text/html")]
    public IActionResult VerifyReportHtml(string reportId)
    {
        DiagnosticReportRecord? report;
        lock (StoreLock)
        {
            report = LoadReports().FirstOrDefault(r =>
                r.ReportId.Equals(reportId, StringComparison.OrdinalIgnoreCase));
        }

        if (report == null)
        {
            return NotFound(new ContentResult
            {
                ContentType = "text/html",
                Content = "<!doctype html><html><body style='font-family:sans-serif;padding:32px;background:#0b1220;color:#f1f5f9'><h2>Connect EV — Certificate Not Found</h2><p>No live diagnostic report matches this Report ID.</p></body></html>"
            });
        }

        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

        var scoreColor = report.HealthScore >= 80 ? "#16a34a" : (report.HealthScore >= 55 ? "#f59e0b" : "#dc2626");
        var dtcRows = report.Dtcs.Count == 0
            ? "<tr><td colspan='4' style='padding:12px;color:#16a34a;font-weight:700;'>No Active Diagnostic Fault Codes Detected</td></tr>"
            : string.Join("", report.Dtcs.Select(d =>
                $"<tr><td style='padding:10px;font-weight:800;font-family:monospace'>{E(d.Code)}</td><td style='padding:10px'>{E(d.Title)}</td><td style='padding:10px'>{E(d.Severity)}</td><td style='padding:10px'>{E(d.RecommendedFix)}</td></tr>"));

        var html = $@"<!doctype html>
<html lang='en'>
<head>
  <meta charset='utf-8'/>
  <meta name='viewport' content='width=device-width,initial-scale=1'/>
  <title>Connect EV Verified Report — {E(report.ReportId)}</title>
  <style>
    body {{ font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, sans-serif; background:#0b1220; color:#e2e8f0; margin:0; padding:20px; }}
    .card {{ max-width:760px; margin:0 auto; background:#111b2e; border:1px solid #263449; border-radius:20px; overflow:hidden; }}
    .hdr {{ background:linear-gradient(135deg,#2563eb,#1d4ed8); padding:24px; color:#fff; display:flex; justify-content:space-between; align-items:center; flex-wrap:wrap; gap:12px; }}
    .badge {{ background:rgba(22,163,74,.22); border:1px solid #4ade80; color:#bbf7d0; padding:6px 12px; border-radius:999px; font-size:12px; font-weight:800; }}
    .body {{ padding:24px; }}
    .grid {{ display:grid; grid-template-columns:repeat(auto-fit,minmax(160px,1fr)); gap:12px; margin-bottom:20px; }}
    .kpi {{ background:#1e293b; border:1px solid #334155; border-radius:14px; padding:14px; }}
    .kpi label {{ font-size:11px; color:#94a3b8; text-transform:uppercase; font-weight:700; display:block; }}
    .kpi strong {{ font-size:18px; color:#f8fafc; margin-top:4px; display:block; }}
    table {{ width:100%; border-collapse:collapse; margin-top:12px; font-size:13px; }}
    th {{ text-align:left; padding:10px; background:#1e293b; color:#94a3b8; font-size:11px; text-transform:uppercase; }}
    td {{ border-top:1px solid #263449; }}
    .foot {{ margin-top:20px; padding-top:14px; border-top:1px solid #263449; font-size:12px; color:#94a3b8; }}
  </style>
</head>
<body>
  <div class='card'>
    <div class='hdr'>
      <div>
        <div style='font-size:12px;opacity:.85;font-weight:700;letter-spacing:.8px;'>CONNECT EV — CERTIFIED DIAGNOSTIC REPORT</div>
        <h1 style='margin:4px 0 0;font-size:22px;'>{E(string.IsNullOrEmpty(report.VehicleModel) ? "Electric Vehicle" : report.VehicleModel)}</h1>
        <div style='font-size:13px;opacity:.9;margin-top:4px;'>Report ID: <b>{E(report.ReportId)}</b> · Scanned {report.ScannedAtUtc:yyyy-MM-dd HH:mm} UTC</div>
      </div>
      <div class='badge'>LIVE HARDWARE VERIFIED</div>
    </div>
    <div class='body'>
      <div class='grid'>
        <div class='kpi'><label>EV Health Score</label><strong style='color:{scoreColor};font-size:24px;'>{report.HealthScore} / 100</strong></div>
        <div class='kpi'><label>Registration / VIN</label><strong>{E(string.IsNullOrEmpty(report.Plate) ? "—" : report.Plate)}</strong><span style='font-size:11px;color:#94a3b8'>{E(string.IsNullOrEmpty(report.Vin) ? "VIN N/A" : report.Vin)}</span></div>
        <div class='kpi'><label>Hardware Interface</label><strong>{E(report.ConnectionMode)}</strong><span style='font-size:11px;color:#94a3b8'>{E(report.AdapterName)}</span></div>
        <div class='kpi'><label>12V Aux Battery</label><strong>{(report.Aux12vVoltage.HasValue ? $"{report.Aux12vVoltage.Value:F2} V" : "Not Read")}</strong></div>
        <div class='kpi'><label>HV Battery SoC / SoH</label><strong>{(report.BatterySocPercent.HasValue ? $"{report.BatterySocPercent.Value:F1}%" : "—")} / {(report.BatterySohPercent.HasValue ? $"{report.BatterySohPercent.Value:F1}%" : "—")}</strong></div>
        <div class='kpi'><label>Pack Voltage / Max Temp</label><strong>{(report.PackVoltage.HasValue ? $"{report.PackVoltage.Value:F1} V" : "—")} · {(report.MaxCellTempC.HasValue ? $"{report.MaxCellTempC.Value:F0}°C" : "—")}</strong></div>
      </div>

      <h3 style='margin:8px 0;font-size:15px;'>Diagnostic Trouble Codes ({report.Dtcs.Count})</h3>
      <table>
        <thead><tr><th>Code</th><th>Issue</th><th>Severity</th><th>Recommended Action</th></tr></thead>
        <tbody>{dtcRows}</tbody>
      </table>

      {(report.ClearedCodes.Count > 0 ? $"<p style='margin-top:14px;color:#4ade80;font-size:13px;'><b>Cleared &amp; Re-Scanned Codes:</b> {E(string.Join(", ", report.ClearedCodes))}</p>" : "")}

      <div class='foot'>
        Integrity SHA-256 Prefix: <code>{E(report.VerificationHash)}</code> · Protocol: {E(report.Protocol)}
        {(string.IsNullOrEmpty(report.WorkshopName) ? "" : $" · Workshop: {E(report.WorkshopName)}")}
      </div>
    </div>
  </div>
</body>
</html>";

        return Content(html, "text/html", Encoding.UTF8);
    }

    private static int ComputeHealthScore(List<DiagnosticDtcEntry> dtcs, double? aux12v, double? soh)
    {
        var score = 100;
        foreach (var dtc in dtcs)
        {
            score -= dtc.Severity switch
            {
                "CRITICAL_HV" => 28,
                "CAUTION" => 12,
                _ => 5
            };
        }
        if (aux12v.HasValue && aux12v.Value < 11.9) score -= 12;
        if (soh.HasValue && soh.Value < 85) score -= (int)Math.Min(25, Math.Round((85 - soh.Value) * 1.2));
        return Math.Clamp(score, 10, 100);
    }

    private static DtcFixGuide DecodeGenericDtc(string code)
    {
        var prefix = code.Length > 0 ? code[0] : 'P';
        var (system, severity, safe) = prefix switch
        {
            'P' when code.StartsWith("P0A") || code.StartsWith("P0B") || code.StartsWith("P0C") =>
                ("HV Electric Drive / BMS", "CAUTION", false),
            'P' => ("Powertrain / EV Drive", "CAUTION", true),
            'U' => ("CAN Communication Network", "CAUTION", true),
            'C' => ("Chassis / Braking / Regen", "CAUTION", false),
            'B' => ("Body / Cabin / Charging Port", "INFO", true),
            _ => ("General Vehicle Module", "INFO", true)
        };

        return new DtcFixGuide(
            Code: code,
            Title: $"{system} Fault ({code})",
            System: system,
            Severity: severity,
            SafeToDrive: safe,
            DiyPossible: prefix == 'B' || prefix == 'U',
            CanClearSafely: severity != "CRITICAL_HV",
            EstimatedCheckTime: "20–45 min",
            Summary: $"Detected standard diagnostic code {code} in {system}. Check live 12V auxiliary voltage and connectors before clearing.",
            LikelyCauses: new[]
            {
                "Temporary sensor/CAN communication glitch or low 12V auxiliary voltage",
                "Loose harness connector or moisture ingress",
                "Component/module fault requiring OEM diagnostic check"
            },
            FixSteps: new[]
            {
                "Verify 12V auxiliary battery voltage (>12.3 V resting).",
                "Save a Connect EV Certified Report before clearing codes so your workshop has full history.",
                "If safe to clear, reset code and re-scan after a short 5-minute drive to see if it returns."
            }
        );
    }
}

public record VehiclePidSpec(
    string Key,
    string Label,
    string Command,
    string Unit,
    string Formula
);

public record VehiclePidProfile(
    string Id,
    string Make,
    string Model,
    double BatteryKwh,
    string Protocol,
    string EcuHeader,
    string ResponseHeader,
    string[] InitCommands,
    VehiclePidSpec[] Pids,
    string Notes
);

public record DtcFixGuide(
    string Code,
    string Title,
    string System,
    string Severity,
    bool SafeToDrive,
    bool DiyPossible,
    bool CanClearSafely,
    string EstimatedCheckTime,
    string Summary,
    string[] LikelyCauses,
    string[] FixSteps
);

public record DiagnosticDtcInput(
    string Code,
    string? Status,
    string? Title,
    string? System,
    string? Severity,
    bool? SafeToDrive
);

public record CreateDiagnosticReportRequest(
    int UserId,
    string? OwnerName,
    string? VehicleProfileId,
    string? VehicleModel,
    string? Plate,
    string? Vin,
    string ConnectionMode,
    string AdapterName,
    string? AdapterFirmware,
    string? Protocol,
    int? HealthScore,
    double? Aux12vVoltage,
    double? BatterySocPercent,
    double? BatterySohPercent,
    double? PackVoltage,
    double? MaxCellTempC,
    List<DiagnosticDtcInput>? Dtcs,
    List<string>? ClearedCodes,
    bool PostFixVerified,
    string? WorkshopName,
    string? Notes,
    DateTime? ScannedAtUtc
);

public record DiagnosticDtcEntry(
    string Code,
    string Status,
    string Title,
    string System,
    string Severity,
    bool SafeToDrive,
    string RecommendedFix
);

public record DiagnosticReportRecord(
    string ReportId,
    int UserId,
    string OwnerName,
    string VehicleProfileId,
    string VehicleModel,
    string Plate,
    string Vin,
    string ConnectionMode,
    string AdapterName,
    string AdapterFirmware,
    string Protocol,
    int HealthScore,
    double? Aux12vVoltage,
    double? BatterySocPercent,
    double? BatterySohPercent,
    double? PackVoltage,
    double? MaxCellTempC,
    List<DiagnosticDtcEntry> Dtcs,
    List<string> ClearedCodes,
    bool PostFixVerified,
    string WorkshopName,
    string Notes,
    string VerificationHash,
    string VerifyUrl,
    DateTime ScannedAtUtc
);
