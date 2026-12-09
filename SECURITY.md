# Security policy

## Supported versions

TokenUsage is in pre-release development. Security fixes target the current `main` branch. No released version has a support promise yet.

## Report a vulnerability

Do not open a public issue for a suspected vulnerability. Use the repository's [private security advisory form](https://github.com/gvastethecreator/tokenusage/security/advisories/new).

Include:

- the affected commit or build
- clear steps to reproduce the issue
- the expected and observed result
- the likely impact
- a small test case when it contains no private data.

Do not send live credentials, session tokens, prompts, conversations, customer data, or unredacted local paths. Use placeholders and state what kind of value was removed.

The maintainer will confirm the report, assess its scope, and coordinate a fix before public disclosure. Response times vary while the project remains pre-release.

## Security boundaries

TokenUsage must not copy or save credentials from another app, or add customer content to diagnostics. The only credential reads are the documented in-memory ones in the [provider matrix](docs/PROVIDER-MATRIX.md): the Claude Code access token for opt-in Claude quota, the GitHub CLI sign-in for Copilot quota, and the email or login shown in **Options › Providers**. Local secrets belong in Windows Credential Locker. Logs and fixtures must use clear fake values.
