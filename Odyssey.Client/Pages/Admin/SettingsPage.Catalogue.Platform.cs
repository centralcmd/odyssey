using MudBlazor;
using Odyssey.Dtos.Application;
using Odyssey.Dtos;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Admin;

public partial class SettingsPage
{
    /// <summary>The catalogue's cards for security, file analysis, email, data and AI recipe import, in display order.</summary>
    private static SettingSection[] PlatformSections() =>
    [
        new("Security", Icons.Material.Filled.Shield,
        [
            new("require2fa", "verified_user", "Require two-factor authentication",
                "Every user must set up an authenticator app to sign in. Stored only — not enforced yet.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.RequireTwoFactor),
                Load: (p, dto) => p.SetBoolLoaded("require2fa", dto.RequireTwoFactor), Write: (p, req) => req.RequireTwoFactor = p.BoolRequest("require2fa")),
            new("registration-approval", "how_to_reg", "Require admin approval for new registrations",
                "New sign-ups stay disabled until an administrator approves the account.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.RegistrationRequireAdminApproval),
                Load: (p, dto) => p.SetBoolLoaded("registration-approval", dto.RegistrationRequireAdminApproval), Write: (p, req) => req.RegistrationRequireAdminApproval = p.BoolRequest("registration-approval")),
            new("email-confirmation", "mark_email_read", "Require email confirmation before sign-in",
                "Users must confirm their email address before their first sign-in is allowed.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.EmailRequireConfirmation),
                Load: (p, dto) => p.SetBoolLoaded("email-confirmation", dto.EmailRequireConfirmation), Write: (p, req) => req.EmailRequireConfirmation = p.BoolRequest("email-confirmation")),
        ]),
        // ── AI file analysis (issue #421 Wave 1) ─────────────────────────────────────────────────
        // Row icons are ligatures resolved against the SELF-HOSTED, frozen classic Material Icons
        // font in wwwroot/fonts — not Material Symbols and not the live Google Fonts set. A name the
        // snapshot lacks does not fall back to nothing: the font ligates the longest prefix it does
        // know and renders the rest as literal text, so "event_upcoming" produced an `event` glyph
        // followed by "_upcoming" — two glyphs in one tile. Use a ligature this client already
        // renders somewhere; that is the only offline proof available that it exists in the snapshot.
        // ONE section, though its rows split across both write claims: SettingSection carries
        // per-ITEM claims, and two same-named sections would emit duplicate group ids and two
        // identical <h2>s. Group icon is an Icons.Material.Filled constant, not a ligature — the
        // group slot renders through MudIcon, where a ligature shows nothing; row icons ARE ligatures.
        new("File analysis", Icons.Material.Filled.SmartToy,
        [
            // ── issue #439. Enabled -> Model -> Provider base URL sit at the TOP of the section: the
            // switch and the destination frame every disclosure row below them. All three take the
            // SECURITY claim, so all three are audited by the derived rule — the switch authorises
            // transferring personal data to a third party, the model is stamped on every job, and the
            // base URL is where the document and the configured API key actually go.
            new("fileAnalysisEnabled", "verified_user", "AI document analysis",
                "When off, no document is sent for analysis and every analysis endpoint answers 503. "
                + "Turning it on does not by itself transfer anything: each analysis still requires the "
                + "user's per-document consent. Read live on every request rather than from the settings "
                + "cache, so turning it off stops the next transfer instead of the next one after a "
                + "30-second window. Every change is written to the audit log.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.FileAnalysisEnabled),
                Load: (p, dto) => p.SetBoolLoaded("fileAnalysisEnabled", dto.FileAnalysisEnabled),
                Write: (p, req) => req.FileAnalysisEnabled = p.BoolRequest("fileAnalysisEnabled")),
            new("fileAnalysisModel", "badge", "Model",
                "The model each analysis is sent to, and the model recorded against it. Analyses already "
                + "completed keep the model they ran under. A stored value that cannot be used makes "
                + "analysis refuse rather than fall back to the shipped default — a job stamp must never "
                + "name a model that did not run.",
                SettingClaim.Security, SettingControl.Text, Max: 128,
                Field: nameof(SystemSettingsUpdate.FileAnalysisModel),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisModel", dto.FileAnalysisModel),
                Write: (p, req) => req.FileAnalysisModel = p.TextRequest("fileAnalysisModel")),
            new("fileAnalysisBaseUrl", "send", "Provider base URL",
                "Where analysis requests are sent. Must be an absolute https:// address with no path — "
                + "the provider appends /v1/messages itself — and the stored API key is sent to this "
                + "host, so change it only to a host you control or trust. Redirects are not followed, so "
                + "the API key and the document reach only this host. The host is recorded on each job — "
                + "GDPR Art. 30(1)(e). Every change is written to the audit log.",
                SettingClaim.Security, SettingControl.Text, Max: 256,
                Field: nameof(SystemSettingsUpdate.FileAnalysisBaseUrl),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisBaseUrl", dto.FileAnalysisBaseUrl),
                Write: (p, req) => req.FileAnalysisBaseUrl = p.TextRequest("fileAnalysisBaseUrl"),
                InputMode: "url", Placeholder: "https://…"),
            new("fileAnalysisProcessor", "corporate_fare", "Data processor",
                "The organisation that receives uploaded documents. Named at the consent gate and in the sentence "
                + "each user affirms. Recorded on each analysis job — GDPR Art. 13(1)(e). Odyssey can only "
                + "advise on the name, not verify it. Every change is written to the audit log.",
                SettingClaim.Security, SettingControl.Text, Max: 128,
                Field: nameof(SystemSettingsUpdate.FileAnalysisProcessor),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisProcessor", dto.FileAnalysisProcessor),
                Write: (p, req) => req.FileAnalysisProcessor = p.TextRequest("fileAnalysisProcessor")),
            new("fileAnalysisProcessorRegion", "public", "Processor region",
                "Where processing happens. Nothing the server can see reveals the real region, so this value is "
                + "trusted as entered — a wrong one is not detectable. Shown at the consent gate and recorded "
                + "on each job — GDPR Chapter V. Every change is written to the audit log.",
                SettingClaim.Security, SettingControl.Text, Max: 128,
                Field: nameof(SystemSettingsUpdate.FileAnalysisProcessorRegion),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisProcessorRegion", dto.FileAnalysisProcessorRegion),
                Write: (p, req) => req.FileAnalysisProcessorRegion = p.TextRequest("fileAnalysisProcessorRegion")),
            new("fileAnalysisLawfulBasis", "gavel", "Lawful basis",
                "Recorded on every job and shown under the affirmation. Change it when the legal analysis "
                + "changes, not to relabel past jobs. Shown at the consent gate under the sentence each user "
                + "affirms. Every change is written to the audit log.",
                SettingClaim.Security, SettingControl.Text, Max: 128,
                Field: nameof(SystemSettingsUpdate.FileAnalysisLawfulBasis),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisLawfulBasis", dto.FileAnalysisLawfulBasis),
                Write: (p, req) => req.FileAnalysisLawfulBasis = p.TextRequest("fileAnalysisLawfulBasis")),
            new("fileAnalysisPrivacyNoticeUrl", "link", "Privacy notice URL",
                "Linked from the consent gate. Absolute https:// only — the value is rendered as a live link. "
                + "Linked at the consent gate — GDPR Art. 13(1)(e). Odyssey checks the URL. Every change is "
                + "written to the audit log.",
                SettingClaim.Security, SettingControl.Text, Max: 256,
                Field: nameof(SystemSettingsUpdate.FileAnalysisPrivacyNoticeUrl),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisPrivacyNoticeUrl", dto.FileAnalysisPrivacyNoticeUrl),
                Write: (p, req) => req.FileAnalysisPrivacyNoticeUrl = p.TextRequest("fileAnalysisPrivacyNoticeUrl"),
                InputMode: "url", Placeholder: "https://…"),
            new("fileAnalysisMaxFutureTransactionDays", "update", "Future-dated transaction window",
                "How far ahead of today an extracted transaction date may fall before it is rejected as a misread.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.FileAnalysisMaxFutureTransactionDaysMin, Max: SystemSettingsBounds.FileAnalysisMaxFutureTransactionDaysMax,
                Field: nameof(SystemSettingsUpdate.FileAnalysisMaxFutureTransactionDays),
                Load: (p, dto) => p.SetIntLoaded("fileAnalysisMaxFutureTransactionDays", dto.FileAnalysisMaxFutureTransactionDays),
                Write: (p, req) => req.FileAnalysisMaxFutureTransactionDays = p.IntRequest("fileAnalysisMaxFutureTransactionDays"),
                Unit: "days"),
            new("fileAnalysisMatchAutoLinkThreshold", "join_inner", "Auto-link confidence threshold",
                "At or above this, an extracted match is linked automatically; below it, suggested for review. "
                + "Higher links less. Each job records the threshold it ran under.",
                // Percent, not Decimal: the value is STORED as a 0.0-1.0 fraction but entered as a
                // whole percent (Odyssey Design System · NumberField). "0.62" gives the reader no clue
                // it is a proportion, and a two-decimal stepper is a fiddly target; the page scales at
                // the control boundary and the stored contract is untouched.
                SettingClaim.Count, SettingControl.Percent,
                Field: nameof(SystemSettingsUpdate.FileAnalysisMatchAutoLinkThreshold),
                Load: (p, dto) => p.SetDecimalLoaded("fileAnalysisMatchAutoLinkThreshold", dto.FileAnalysisMatchAutoLinkThreshold),
                Write: (p, req) => req.FileAnalysisMatchAutoLinkThreshold = p.DecimalRequest("fileAnalysisMatchAutoLinkThreshold"),
                DecimalMin: 0.01m, DecimalMax: 1.00m, Unit: "%"),
            // ── issue #434 keys 1-3. MaxTokens takes the SECURITY claim: it is a direct third-party
            // spend lever, and AuditChanges is derived from that claim, so it is the only way a change
            // to it gets an audit entry. The Photos group below mixes claims for the same reason,
            // which correctly fires the existing partial-permissions note.
            new("fileAnalysisMaxTokens", "format_list_numbered", "Maximum response tokens",
                "The output ceiling on each extraction call. A lower value truncates long statements; a "
                + "higher one costs more per document. Each job records the value it ran under, so a "
                + "truncated extraction stays distinguishable from a model failure.",
                SettingClaim.Security, SettingControl.Number, Min: SystemSettingsBounds.FileAnalysisMaxTokensMin, Max: SystemSettingsBounds.FileAnalysisMaxTokensMax,
                Field: nameof(SystemSettingsUpdate.FileAnalysisMaxTokens),
                Load: (p, dto) => p.SetIntLoaded("fileAnalysisMaxTokens", dto.FileAnalysisMaxTokens),
                Write: (p, req) => req.FileAnalysisMaxTokens = p.IntRequest("fileAnalysisMaxTokens")),
            new("fileAnalysisMatchTimeoutSeconds", "history_toggle_off", "Match timeout",
                "How long the match call may run before the job is marked failed and falls back to manual "
                + "review.",
                SettingClaim.Count, SettingControl.Number, Min: SystemSettingsBounds.FileAnalysisMatchTimeoutSecondsMin, Max: SystemSettingsBounds.FileAnalysisMatchTimeoutSecondsMax,
                Field: nameof(SystemSettingsUpdate.FileAnalysisMatchTimeoutSeconds),
                Load: (p, dto) => p.SetIntLoaded("fileAnalysisMatchTimeoutSeconds", dto.FileAnalysisMatchTimeoutSeconds),
                Write: (p, req) => req.FileAnalysisMatchTimeoutSeconds = p.IntRequest("fileAnalysisMatchTimeoutSeconds"),
                Unit: "sec"),
            // Administrator guidance (issues #433, #434). Multi-line LongText rows: an OdsNoteField counted
            // against the NORMALISED length the server stores, with no native maxlength — an over-limit
            // paste is kept and explained, never truncated. Validated by the shared PromptAdditionRule.
            new("fileAnalysisExtractionPromptAddition", "edit_note", "Extraction guidance",
                "Optional. Extra instructions added to every statement extraction, after Odyssey's own rules — "
                + "for example how your bank formats dates or which lines aren't transactions. Sent to "
                + ProcessorToken + " with each analysis. Don't include personal data or passwords. Each analysis "
                + "records the guidance it ran under; the analysis log shows its fingerprint, never the text.",
                SettingClaim.Count, SettingControl.LongText, Max: PromptAdditionRule.MaxLength,
                Field: nameof(SystemSettingsUpdate.FileAnalysisExtractionPromptAddition),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisExtractionPromptAddition", dto.FileAnalysisExtractionPromptAddition),
                Write: (p, req) => req.FileAnalysisExtractionPromptAddition = p.TextRequest("fileAnalysisExtractionPromptAddition"),
                Placeholder: PromptPlaceholder,
                AllowEmpty: true,
                Rule: PromptAdditionRule.Validate),
            new("fileAnalysisMatchPromptAddition", "rule", "Matching guidance",
                "Optional. Extra instructions for matching transactions to contacts and tags — for example local "
                + "prefixes such as VIPPS* or BankAxept. Sent to " + ProcessorToken + " with each match. Don't "
                + "include personal data or passwords. Each match records the guidance it ran under; the analysis "
                + "log shows its fingerprint, never the text.",
                SettingClaim.Count, SettingControl.LongText, Max: PromptAdditionRule.MaxLength,
                Field: nameof(SystemSettingsUpdate.FileAnalysisMatchPromptAddition),
                Load: (p, dto) => p.SetTextLoaded("fileAnalysisMatchPromptAddition", dto.FileAnalysisMatchPromptAddition),
                Write: (p, req) => req.FileAnalysisMatchPromptAddition = p.TextRequest("fileAnalysisMatchPromptAddition"),
                Placeholder: PromptPlaceholder,
                AllowEmpty: true,
                Rule: PromptAdditionRule.Validate),
        ]),
        // ── Transactional email (issue #421 Wave 2, extended by issue #8) ─────────────────────────
        // Row icons are ligatures the client already renders elsewhere — see the note above the File
        // analysis section for why an unproven name is not a safe guess here.
        //
        // The TRANSPORT rows come first, matching the design system's Email group: they frame
        // everything below them — whether mail leaves at all, where it goes, and whether the
        // credential beneath them travels encrypted. Issue #421 Non-Goal 2 kept them out of this store
        // entirely (a writable host harvests the relay credential, because the sender connects and
        // THEN authenticates); issue #8 moved them and closed that structurally instead — changing the
        // host, or turning STARTTLS off, clears the stored credential in the same transaction. Save()
        // gates on a confirmation before either lands.
        new("Email", Icons.Material.Filled.MarkEmailRead,
        [
            new("emailSmtpHost", "send", "SMTP host",
                "The relay every transactional mail is sent through. A hostname or IP literal only — no scheme, port, path or credentials. Empty means mail is not configured: every send is logged and skipped. "
                + "The client connects before it authenticates, so whatever host is set here receives the "
                + "stored SMTP credential. Changing it clears that credential in the same save, and the "
                + "change binds on the next send with no restart.",
                SettingClaim.Security, SettingControl.Text, Max: EmailSmtpHostRule.MaxLength,
                Field: nameof(SystemSettingsUpdate.EmailSmtpHost),
                Load: (p, dto) => p.SetTextLoaded("emailSmtpHost", dto.EmailSmtpHost),
                Write: (p, req) => req.EmailSmtpHost = p.TextRequest("emailSmtpHost"),
                InputMode: "url",
                Placeholder: "smtp.example.net",
                // Empty is the "not configured" state and the only route back to it — see the flag.
                AllowEmpty: true,
                Rule: EmailSmtpHostRule.Validate),
            new("emailSmtpPort", "format_list_numbered", "SMTP port",
                "The port the relay is reached on. 587 for STARTTLS submission, 465 for implicit TLS, 25 for an "
                + "unauthenticated internal relay. Changing it, to any other port, clears the stored SMTP credential "
                + "in the same save: every port is a live listener, so a new port is a different endpoint the "
                + "credential was not entered for.",
                SettingClaim.Security, SettingControl.Number,
                // Named from the shared bound pair, never a literal: the same two constants drive the
                // server's [Range], the registry descriptor and the send path's read clamp.
                Min: SystemSettingsBounds.EmailSmtpPortMin, Max: SystemSettingsBounds.EmailSmtpPortMax,
                Field: nameof(SystemSettingsUpdate.EmailSmtpPort),
                Load: (p, dto) => p.SetIntLoaded("emailSmtpPort", dto.EmailSmtpPort),
                Write: (p, req) => req.EmailSmtpPort = p.IntRequest("emailSmtpPort")),
            new("emailUseStartTls", "lock", "Use STARTTLS",
                "Upgrade the connection to TLS after connecting — the right setting for port 587. Turn it off only for implicit TLS on 465, where the connection is encrypted from the start. "
                + "Turning it off clears the stored SMTP credential in the same save: a credential entered "
                + "for an encrypted transport must not be replayed over a cleartext one, where passive "
                + "network position alone is enough to read it.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.EmailUseStartTls),
                Load: (p, dto) => p.SetBoolLoaded("emailUseStartTls", dto.EmailUseStartTls),
                Write: (p, req) => req.EmailUseStartTls = p.BoolRequest("emailUseStartTls")),
            new("emailClientBaseUrl", "link", "Client base URL",
                "The public origin every confirmation and password-reset link is composed against. Absolute https:// with no query, fragment or credentials; http:// is accepted for loopback addresses so the dev stack keeps working. "
                + "Anyone who can change this receives password-reset tokens for any address they know, so "
                + "the value is audited by host and checked against the origin you are browsing from. Empty "
                + "means links cannot be composed and the reset mail carries a code to paste instead.",
                SettingClaim.Security, SettingControl.Text, Max: EmailClientBaseUrlRule.MaxLength,
                Field: nameof(SystemSettingsUpdate.EmailClientBaseUrl),
                Load: (p, dto) => p.SetTextLoaded("emailClientBaseUrl", dto.EmailClientBaseUrl),
                Write: (p, req) => req.EmailClientBaseUrl = p.TextRequest("emailClientBaseUrl"),
                InputMode: "url",
                Placeholder: "https://odyssey.example.net",
                AllowEmpty: true,
                Rule: EmailClientBaseUrlRule.Validate),
            new("emailFromAddress", "alternate_email", "From address",
                "The sender on every transactional mail. Must stay an address the relay is authorised to send "
                + "as, or SPF/DKIM will fail and mail will be dropped silently.",
                SettingClaim.Security, SettingControl.Text, Max: 256,
                Field: nameof(SystemSettingsUpdate.EmailFromAddress),
                Load: (p, dto) => p.SetTextLoaded("emailFromAddress", dto.EmailFromAddress),
                Write: (p, req) => req.EmailFromAddress = p.TextRequest("emailFromAddress"),
                InputMode: "email"),
            new("emailFromName", "badge", "From name",
                "The display name beside the sender address.",
                SettingClaim.Security, SettingControl.Text, Max: 128,
                Field: nameof(SystemSettingsUpdate.EmailFromName),
                Load: (p, dto) => p.SetTextLoaded("emailFromName", dto.EmailFromName),
                Write: (p, req) => req.EmailFromName = p.TextRequest("emailFromName")),
            new("emailPerRecipientLimit", "filter_list", "Messages per recipient",
                "How many mails one address may receive per window. Bounds password-reset flooding.",
                SettingClaim.Security, SettingControl.Number, Min: SystemSettingsBounds.EmailPerRecipientLimitMin, Max: SystemSettingsBounds.EmailPerRecipientLimitMax,
                Field: nameof(SystemSettingsUpdate.EmailPerRecipientLimit),
                Load: (p, dto) => p.SetIntLoaded("emailPerRecipientLimit", dto.EmailPerRecipientLimit),
                Write: (p, req) => req.EmailPerRecipientLimit = p.IntRequest("emailPerRecipientLimit")),
            new("emailPerRecipientWindowMinutes", "timelapse", "Recipient window",
                "The window the per-recipient limit is counted over. A longer window is a tighter throttle.",
                SettingClaim.Security, SettingControl.Number, Min: SystemSettingsBounds.EmailPerRecipientWindowMinutesMin, Max: SystemSettingsBounds.EmailPerRecipientWindowMinutesMax,
                Field: nameof(SystemSettingsUpdate.EmailPerRecipientWindowMinutes),
                Load: (p, dto) => p.SetIntLoaded("emailPerRecipientWindowMinutes", dto.EmailPerRecipientWindowMinutes),
                Write: (p, req) => req.EmailPerRecipientWindowMinutes = p.IntRequest("emailPerRecipientWindowMinutes"),
                Unit: "min"),
            // ── issue #434 key 14. RAISE-ONLY, and the first row on this page with a server-published
            // FLOOR — the reason SettingItem needed MinFrom to mirror MaxFrom. The static Min names the
            // same shared constant the server's [Range] minimum does, so the load-phase fallback and
            // the published floor are the same number rather than two literals that could drift.
            new("emailMaxTrackedRecipients", "send", "Tracked recipients",
                "How many addresses the throttle holds at once. At capacity it stops throttling, so a "
                + "smaller table weakens the limit above rather than tightening it. Raising it also speeds the "
                + "sweep that brings the table back under capacity. Existing entries age out "
                + "over up to a full window, so a change is not instant in either direction.",
                SettingClaim.Security, SettingControl.Number,
                Min: SystemSettingsDefaults.EmailMaxTrackedRecipients, Max: SystemSettingsBounds.EmailMaxTrackedRecipientsMax,
                Field: nameof(SystemSettingsUpdate.EmailMaxTrackedRecipients),
                Load: (p, dto) => p.SetIntLoaded("emailMaxTrackedRecipients", dto.EmailMaxTrackedRecipients),
                Write: (p, req) => req.EmailMaxTrackedRecipients = p.IntRequest("emailMaxTrackedRecipients"),
                MinFrom: dto => dto.EmailMaxTrackedRecipientsFloor),
        ]),
        new("Data", Icons.Material.Filled.Storage,
        [
            // Background jobs (issue #409 §3.6): the worker prunes finished runs older than this once an hour.
            new("jobRunRetentionDays", "history", "Background job history",
                "How long a finished background-job run is kept in the run log before it is removed.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.JobRunRetentionDaysMin, Max: SystemSettingsBounds.JobRunRetentionDaysMax,
                Field: nameof(SystemSettingsUpdate.JobRunRetentionDays),
                Load: (p, dto) => p.SetIntLoaded("jobRunRetentionDays", dto.JobRunRetentionDays),
                Write: (p, req) => req.JobRunRetentionDays = p.IntRequest("jobRunRetentionDays"),
                Unit: "days"),
        ]),
        // ── AI recipe import (issue #602). The switch is an integration switch (settings.md): its own row,
        // independent of AI document analysis, with the security claim because it authorises sending recipe
        // sources to the processor configured under File analysis. Retention is a plain count.
        new("AI recipe import", Icons.Material.Filled.AutoAwesome,
        [
            new("recipeImportEnabled", "auto_awesome", "AI recipe import",
                "When off, no recipe text or file is sent to the AI processor: Import with AI is unavailable and "
                + "imports still waiting fail without sending. Imports already made stay readable. It uses the "
                + "processor, model, address and API key set under File analysis. Read live on every request. "
                + "Every change is written to the audit log.",
                SettingClaim.Security,
                Field: nameof(SystemSettingsUpdate.RecipeImportEnabled),
                Load: (p, dto) => p.SetBoolLoaded("recipeImportEnabled", dto.RecipeImportEnabled),
                Write: (p, req) => req.RecipeImportEnabled = p.BoolRequest("recipeImportEnabled")),
            new("recipeImportRetentionDays", "auto_delete", "Keep imports for",
                "How long a finished recipe import keeps the text and files that were sent and its draft recipe. "
                + "After that they are removed; a record that something was sent stays. Recipes already created are never affected.",
                SettingClaim.Count, SettingControl.Number,
                Min: SystemSettingsBounds.RecipeImportRetentionDaysMin, Max: SystemSettingsBounds.RecipeImportRetentionDaysMax,
                Field: nameof(SystemSettingsUpdate.RecipeImportRetentionDays),
                Load: (p, dto) => p.SetIntLoaded("recipeImportRetentionDays", dto.RecipeImportRetentionDays),
                Write: (p, req) => req.RecipeImportRetentionDays = p.IntRequest("recipeImportRetentionDays"),
                Unit: "days"),
        ]),
    ];
}
