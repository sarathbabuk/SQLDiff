# Customer release gate

The code is a release candidate. The following external requirements cannot be satisfied by changing source files alone:

- A named legal publisher, approved commercial terms/EULA, and review of bundled third-party redistribution obligations.
- A trusted publisher code-signing certificate and a verified timestamped installer signature. Do not replace this with a self-signed certificate and call it trusted.
- A public support/security contact, escalation process, supported-version and patch policy, and any promised service level.
- Pilot feedback and evidence of willingness to pay from the chosen customer segment. Product-market fit has not been established by this repository.
- Qualification of the claimed database/platform matrix, representative large-schema and load tests, failure/cancellation/disconnect drills, and independent security assessment appropriate to the customer's requirements.
- Privacy and procurement disclosures consistent with actual behavior. No compliance certification is claimed.

The release script enforces clean dependency audits, locked restores, tests, signed binaries and installer for customer releases, an approved EULA input, component inventory, and archive checksums. Internal previews are visibly labeled unsigned. A successful build is necessary but does not waive the requirements above.

Suggested initial market: Windows SQL Server teams that need a local, review-oriented schema comparison workflow. Validate this positioning with design partners before setting price or making enterprise deployment guarantees. Compare saved workflow time, adoption, support effort, and correctness against their existing tools.
