# ADR-0007: Email alerts without accounts

Date: 2026-12-26. Status: accepted.

## Context

Version 1 promises an email for a saved search after each weekly run (spec §3 item 7). RF-09 allows at most one email per alert per run, listing only contracts new since the previous one, and CA-08 requires the list to be exactly the new contracts that match. The site has no accounts, and an email address is personal data, so the design has to keep as little as possible and make leaving easy. The email service is not chosen yet (spec §10, question 2).

## Decision

- **No accounts. An alert is an address and a search.** The search is stored as its filters in a normalised query string (`q=…&district=…`, in a fixed order, without sort or page). The API, the web app and the alerts read it with the same parser (`ContractQueryParser`), so an alert finds what the same search on the site finds.
- **Double opt-in.** Asking for an alert sends a confirmation email and nothing else. Only the SHA-256 of the confirmation token is stored; the link works once and for 7 days. Unconfirmed alerts and their addresses are deleted after 7 days. The API answers the same way whether the address already had the alert, so it doesn't reveal who has alerts. A new confirmation for the same alert goes out at most every 15 minutes, each address can hold 20 alerts, and each IP can ask for 10 per hour.
- **Cancel links are signed, not stored.** The link at the end of each email is `id.HMAC-SHA256(key, id)`, so the database holds no second secret and a leaked database can't be used to cancel alerts. Mail apps get a one-click unsubscribe button (RFC 8058, `List-Unsubscribe-Post`). Cancelling deletes the alert and its address.
- **Tokens travel after `#`.** The links are `/alertas/confirmar#token` and `/alertas/gerir#token`. Browsers never send the fragment, so tokens stay out of server logs and `Referer` headers; the page posts the token to the API.
- **"New" means first loaded after the alert's last email.** Each search document carries `first_seen_run`. An alert keeps `last_run_id`, and its email lists the contracts with `last_run_id < first_seen_run ≤ this run` that match. A contract that was corrected but already existed is not new. Confirming an alert sets `last_run_id` to the latest run, so the first email has only contracts from later runs.
- **At most one email per run (RF-09).** Before sending, the worker inserts an `alert_deliveries` row for the alert and run. If the row exists, from an earlier attempt that may have sent the email, nothing is sent again. After a send that failed, `last_run_id` stays where it was, so the next email includes the contracts the failed one missed. The cost is that an email interrupted between sending and recording can be followed by one that repeats its contracts; that is better than sending one twice in the same run or losing contracts.
- **Alerts run after indexing.** The worker sends alerts only when the run was indexed, so they search what the run loaded.
- **SMTP through MailKit.** Any transactional email service speaks SMTP, so the service is a configuration choice (`Alerts:SmtpHost`, port, security, user and password). In development, Mailpit in `docker-compose.yml` keeps every email and sends none.
- **A mapping change rebuilds the index.** Adding `first_seen_run` changed the mapping. The indexer stores a hash of the mapping in each index's `_meta`, and a weekly update that finds a different hash rebuilds instead of failing on a document the old mapping refuses.

## Measured

On the full data set, an alert for «refeições escolares» in Braga, made to treat every contract as new: 400 matching contracts, 30 listed, the rest linked to the search, sent through Mailpit in under a second. Sending the same run again sent nothing.

## Consequences

- Before alerts go public, the server needs a signing key of at least 32 characters (`Alerts__SigningKey`), the same in the API and the worker, and an SMTP account. Changing the key breaks the cancel links in emails already sent; the one-click button and the confirmation flow still work for new emails.
- An alert cannot be edited. To change the search, cancel it and create another.
