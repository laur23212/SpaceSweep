# Code signing & antivirus false positives

SpaceSweep does nothing malicious, but it legitimately does things malware also does: it ends
processes, deletes files in bulk, elevates for some actions, edits the registry, and (when you opt
in) downloads a new `SpaceSweep.exe` and replaces itself. Heuristic antivirus engines score those
behaviours, and an **unsigned, brand-new binary with no download history starts from zero trust**,
so a false positive like Bitdefender's is common for this kind of tool.

The fix is to make SpaceSweep *verifiably* trustworthy. In order of impact:

## 1. Report the false positive (do this today, it's free)

- **Bitdefender:** <https://www.bitdefender.com/submit> — pick *False Positive*, attach
  `SpaceSweep.exe` (or the detected file), add a screenshot of the detection and a line explaining
  it's your own open-source disk-cleanup tool with the source at the GitHub repo. Bitdefender says
  confirmed false alarms are corrected within hours.
- **Microsoft Defender:** <https://www.microsoft.com/wdsi/filesubmission> (choose "software
  developer"). Worth doing even if Defender isn't flagging it yet.
- **See every engine at once:** upload to <https://www.virustotal.com>. That shows which of ~70
  engines flag it, so you can report to each and track whether signing/reputation clears them.

As a stop-gap on your own PC, add an exclusion for the install folder
(`%LOCALAPPDATA%\Programs\SpaceSweep`) in Bitdefender → Protection → Antivirus → Settings →
Exclusions.

## 2. Sign it (the real, lasting fix)

A digital signature ties every build to a verified identity and lets reputation accumulate against
*you* instead of against each new file's hash. Note: **EV certificates no longer give instant
SmartScreen trust** (Microsoft removed that in 2024) — with any option, early downloads may still
warn until reputation builds, but a stable signed identity is what makes that happen at all.

You're in the EU (Romania), which rules some options in or out:

| Option | Cost | Fits you? |
|---|---|---|
| **Certum Open Source Code Signing** | ~€70–90/yr | **Best fit.** A Polish (EU) CA that issues code-signing certs to **individual** open-source developers — SpaceSweep's public repo qualifies. Cert lives on a cloud HSM or USB token. |
| **Azure Artifact Signing** (formerly Trusted Signing) | ~$9.99/mo | Only if you register as an **organization** (SRL/PFA). Microsoft's individual tier is USA/Canada only; the org tier covers the EU. Microsoft-managed, no token to handle. |
| **OV certificate** (Sectigo, DigiCert…) | ~$150–300/yr | Works worldwide. Since 2023 the private key must live on a hardware token or cloud HSM, so there's no `.pfx` file to misplace. |

Avoid self-signed certificates — Windows doesn't trust them and SmartScreen blocks them harder.

Once you have a certificate, the GitHub build is already wired to sign automatically — see
`.github/workflows/build.yml` (the "Sign the exe" step) and set the repository
variable `SIGN` to `true` plus the signing secrets. The signed `SpaceSweep.exe` is then what gets
tested and released, and SpaceSweep's own updater will only accept a new version signed by the
**same** publisher.

## 3. Don't do the opposite

Packing, obfuscation, or "crypter"-style tricks to dodge scanners make the detection rate **worse**
and make SpaceSweep genuinely indistinguishable from malware. The project stays plain, readable,
and open for exactly that reason.

## 4. Let reputation build

Reputation accrues with downloads over time against a consistent signed identity. Keeping the same
certificate, a real project page (the GitHub repo), and honest release notes all feed it. The more
people run a signed SpaceSweep, the faster the warnings fade.
