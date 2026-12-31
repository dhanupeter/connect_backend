# Connect EV Backend — Release Notes & Branching Workflow

## Branching & Cost-Saving Release Process
- **`stage` branch (work here):** All daily changes and pushes go to `stage` (or feature branches merged into `stage`). Pushing to `stage` does **NOT** trigger any Docker build or VM deploy (zero CI cost).
- **`main` branch (production auto-deploy):** Merging `stage` into `main` automatically builds & deploys the `connect-api` Docker container to the `connectnexa-india` VM (default port `8086 -> 10000`, overridable via `CONNECT_API_PORT`).
- Manual trigger (**Actions → Run workflow**) and `v*` release tags also work anytime.
- After every push/merge, append a short entry below.

## Required GitHub Repository Secrets
Add under **Settings → Secrets and variables → Actions**:
- `GCP_SA_KEY` *(required)* — Google Cloud service account JSON key with Compute Engine SSH access to `connectnexa-india`.
- `GCP_PROJECT_ID` *(optional)* — GCP project ID hosting `connectnexa-india` (auto-discovered if omitted).
- `GCP_VM_NAME` *(optional)* — Defaults to `connectnexa-india`.
- `GCP_VM_ZONE` *(optional)* — Auto-discovered if omitted.
- `CONNECT_API_PORT` *(optional variable or secret)* — Host port on the VM (defaults to `8086` to avoid conflicting with `rating-api` on `8085`).

---

## Latest Changes on `stage` (Ready to Merge → `main`)
- Configure `stage → main` auto-deploy workflow (`.github/workflows/deploy-vm.yml`) targeting `connectnexa-india` VM.
- Add `GET /health` endpoint in `Program.cs` for automated container health verification.
- Add `GET /api/app-version` and `POST /api/app-version` for Play Store update alerts & CI release sync.
- Add `DELETE /api/auth/account/{userId}` for Google Play account & data deletion compliance.
- Add `POST /api/chat/sos` for 1-tap Battery SOS SignalR broadcast and nearby high-priority FCM push alerts.
- Add `EvCommunityController` (`/api/ev-community/*`): real delivered kW / power-cut / ICE'd bay station pulse check-ins with family amenities, virtual charging queue + 80%+ vacate-bay nudge, peer-to-peer emergency 15A socket hosts, and India CPO helpline/tariff directory.
- **Zero Temp/Fake Data Cleanup:** Removed pre-seeded demo users (`UserRepository`), hardcoded fallback stations (`StationRepository`), sample pulses/15A hosts (`EvCommunityController`), fabricated default plates/phones/vehicles (`AuthController`, `VehicleRepository`, `ChatModels`), and random Unsplash upload redirects (`Program.cs`); mounted persistent `/var/lib/connect-api:/data` in `deploy-vm.yml`.
- **Android Pro Diagnostics & Certified Report Engine:** Added `DiagnosticsController` (`/api/diagnostics/profiles`, `/fix-guides`, `/reports`, and public HTML certificate `/verify/{reportId}`) with versioned India 4W EV OBD-II/UDS PID profiles (Tata, MG, Mahindra, Hyundai/Kia, BYD), EV DTC Fix-Guide knowledge base + SAE J2012 fallback decoder, and SHA-256 tamper-evident report persistence to `DATA_DIR`.
