# ADR-0008: Signals as written rules, computed in SQL after each run

Date: 2026-12-26. Status: accepted.

## Context

RF-10 asks for signals: patterns in the contracts that deserve a second look. A signal shown next to a named company or authority can read as an accusation, so each one has to be a rule anyone can check: a written definition with its rule, its threshold, the source of the threshold and what the rule can't see. Thresholds come from the law, so a value is only used once it has been read in a source.

## Decision

- **Two signals to start, both checkable from the published fields.**
  - `direct_award_after_limit`: a value-based direct award (art. 20.º, n.º 1, d) for goods and services, art. 19.º, d) for works) to a company that, before the award was decided, had already been awarded by the same authority, by value-based direct awards of the same article, contracts signed in that year or the two before, with a total price at or above 20 000 € (goods and services) or 30 000 € (works). This follows art. 113.º, n.º 2, of the CCP as read in IMPIC's Orientação Técnica 01/CCP/2018: only value-based awards count, the sum is per entity regardless of CPV code, direct awards and prior consultations are counted apart, and contracts from before 2018 count. Pre-2018 value-based awards (alínea a)) are summed but only contracts signed from 2018 are evaluated.
  - `single_bid`: a public tender whose published list of bidders (`concorrentes`) has one name. Tenders without a list are not evaluated.
- **Only until 30 September 2026 for the first signal.** Decreto-Lei n.º 177/2026 raised the thresholds for procedures started from 1 October 2026. The data has no procedure start date and the new art. 113.º limits were not confirmed, so later contracts are not evaluated rather than judged against the wrong limit.
- **Facts, not scores.** Each flagged contract stores the facts behind the signal (`contract_signals.details`: the sum, the number of earlier contracts, the first year counted and the 20 most recent earlier contracts). The web app writes these as sentences and links the earlier contracts. There is no combined risk score and no ranking of entities.
- **Every count has its denominator.** `signal_years` stores, per year, how many contracts each rule looked at and how many it flagged, so the pages show a rate.
- **Computed in SQL after the entities, in one transaction.** The rules need the entities (ADR-0003), so they run after them; a failure leaves the previous signals and marks the run partial. Contracts whose signals changed get `touched_run_id` set, so the weekly index update carries them. `dotnet run -- signals` recomputes them on demand.
- **Individuals never take part** (ADR-0004): only contracts with one authority and one awardee identified by NIF, both entities, are evaluated.
- **The wording.** Every signal page, contract and entity section says that a signal is not evidence of wrongdoing. Signals are shown in the ink colours, as plain tags, never in red.

## Measured

On the full data set (2 318 805 contracts): 283 972 direct awards evaluated, 15 845 flagged; 201 617 public tenders with a list of bidders, 20 213 with one. Computing both takes 29 s. Reading the legal basis with a regular expression per contract took 104 s; there are only 23 distinct texts, so each is read once and joined back.

## Consequences

- The thresholds and the last evaluated date are constants in `SignalBuilder`. When the post-2026 limits of art. 113.º are confirmed in a source, they can be added with their start date.
- The rule can't see what the law looks at but the data lacks: the date of the invitation, services that share a NIF but are counted apart (art. 113.º, n.º 3 and 4), wrongly filled legal bases, and direct awards not published as «Ajuste Direto Regime Geral». The definition pages list these limits.
