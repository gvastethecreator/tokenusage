# Pricing refresh report

Generated from bounded projections of allowlisted official pricing pages. No fetched page content is stored.

## Source checks

| Source | Scope | Result | Projection |
|---|---|---|---|
| anthropic-model-pricing | directProviderApi | markers matched (22/22) | `a4e781605749` |
| cursor-gemini-3-8-pricing | hostSpecific | markers matched (4/4) | `f30146c12f3e` |
| cursor-gemini-4-argon-pricing | hostSpecific | markers matched (4/4) | `a3a216af7eb4` |
| cursor-gemini-4-carbon-pricing | hostSpecific | markers matched (4/4) | `bc1b75a775a7` |
| cursor-gemini-4-hydrogen-pricing | hostSpecific | markers matched (4/4) | `2c821c5b0664` |
| cursor-grok-4-7-pricing | hostSpecific | markers matched (9/9) | `ec8bef93034e` |
| cursor-model-pricing | hostSpecific | markers matched (8/8) | `7354a499be7b` |
| cursor-muse-spark-pricing | hostSpecific | markers matched (6/6) | `1cfd6d308eb9` |
| cursor-muse-wonder-pricing | hostSpecific | markers matched (6/6) | `8e49f8fdcccf` |
| google-gemini-api-pricing | directProviderApi | markers matched (22/22) | `60fd5ed5ba36` |
| moonshot-model-pricing | directProviderApi | markers matched (15/15) | `aed7ab7ae76e` |
| openai-astra-6-2-pricing | directProviderApi | markers matched (7/7) | `0b1147506c09` |
| openai-astra-6-3-pricing | directProviderApi | markers matched (10/10) | `16b190f8b043` |
| openai-astra-pricing | directProviderApi | markers matched (7/7) | `7fbd2f696250` |
| openai-cyber-pricing | directProviderApi | markers matched (7/7) | `a524a5389215` |
| openai-cyber-six-pricing | directProviderApi | markers matched (9/9) | `e7d9ebad83ba` |
| openai-flagship-pricing | directProviderApi | markers matched (8/8) | `ba99ea40026d` |
| openai-model-pricing | directProviderApi | markers matched (6/6) | `94fbab253770` |
| openai-sol-6-2-pricing | directProviderApi | markers matched (7/7) | `842ffb12f444` |
| openai-terra-pricing | directProviderApi | markers matched (7/7) | `e48952f60330` |
| xai-grok-build-fast-pricing | hostSpecific | markers matched (8/8) | `edcb4f0068be` |
| xai-model-pricing | directProviderApi | markers matched (5/5) | `fab1e84d087a` |
| zai-model-pricing | directProviderApi | markers matched (6/6) | `a07e92c75a18` |

## Catalog candidates

Expected markers are present. This check does not compare model-price rows or detect new models.

## Evidence candidates

- Review and re-date `cursor-gemini-3-8-pricing`.
- Review and re-date `cursor-grok-4-7-pricing`.
- Review and re-date `cursor-muse-spark-pricing`.
- Review and re-date `cursor-muse-wonder-pricing`.
- Review and re-date `openai-astra-pricing`.
- Review and re-date `openai-cyber-pricing`.
- Review and re-date `xai-model-pricing`.

## Scheduled transitions

- `gemini-3.6-flash` needs its next rate reviewed by 2027-01-01T00:00:00.0000000+00:00; apply only a verified successor rate.
- `gemini-3.7-flash` needs its next rate reviewed by 2027-01-01T00:00:00.0000000+00:00; apply only a verified successor rate.
- `gemini-3.8-flash` needs its next rate reviewed by 2027-01-01T00:00:00.0000000+00:00; apply only a verified successor rate.

## Result

Review required. The workflow may update one draft pull request; a human must edit, approve, and merge it.
