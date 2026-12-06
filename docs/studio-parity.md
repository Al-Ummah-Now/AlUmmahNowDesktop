# Studio parity: web Studio and desktop Studio

The owner's rule (2026-12-06): **desktop Studio does everything web Studio does**, on Windows and on Linux.
This page lists every web Studio page, tab, filter, bulk action, dialog and setting, read from the web code
(`AlUmmahNow/apps/web/src/app/[locale]/studio`, `components/studio`, `lib/studio`, strings in
`packages/shared-types/src/i18n-studio.ts`), and says where desktop Studio stands.

- **done**: the same feature, labels (en/ar) and order on Windows and Linux.
- **partial**: some of it exists; the cell says what is missing.
- **missing**: no desktop surface.
- **desktop-only** rows (Upload page, Captions page, Reports, Encode, Editor) stay; the web has them inside other pages.

Web paths are relative to `apps/web/src`: `R/` = `app/[locale]/studio/[channelId]/`, `C/` = `components/studio/`.
Every API path is on api-videos and sends the `channelId` header. Desktop calls go through CoreBridge
(`IStudioApi` via aun-core, or `StudioHttpClient` for unversioned `/api/...` routes).

Rows marked **(FIX)** belong to the parallel STUDIO-DESK-FIX work (Upload crash, Analytics hidden, Videos paging,
Videos Failed / Needs update / Needs re-upload filters); parity PRs rebase on it and do not duplicate it.

Baseline: AlUmmahNowDesktop `main` at `1e11bdc` (v0.1.7), AlUmmahNow `main` at `0876a275d`.

## 1. Shell and navigation

The web nav (`lib/studio/nav.ts`), in order: Dashboard, Content (Videos, Live, Move from YouTube, Posts), Analytics,
Comments, Playlists, Customization (Profile, Layout, Design), Social, Site, Settings (General, Permissions, Brand kit).
Each item and tab is hidden by channel role capability and feature switch (`GET /api/me/features`), never shown
disabled. Desktop today: Upload, Videos, Live, Captions, Analytics, Reports, Channels and brand, Encode, Editor,
Settings.

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Nav order and labels as on the web (Dashboard … Settings; en/ar «لوحة التحكم» … «الإعدادات») with desktop-only pages kept | `lib/studio/nav.ts:62`, `C/StudioFrame.tsx:165` | partial: different order, Analytics is «الإحصاءات» (web «التحليلات»), no Content/Customization/Settings tabs | — |
| Hide items by role capability (`video.view_private`, `comment.moderate`, `analytics.view`, `playlist.manage`, `channel.edit`, `channel.design`, `members.view`, `post.manage`, `live.manage`/`live.moderate`, `video.upload`) | `lib/studio/nav.ts:62-102` | partial: Live and Upload only | `GET /api/channels/access` (capabilities) |
| Hide items by feature (`live`, `youtubeImport`, `social`, `site`, `upload`) | `lib/studio/server.ts:53` | partial: `upload`, `live` | `GET /api/me/features?channelId`, `GET /api/sites/channel/:id` |
| Section tab strip (Content, Customization, Settings tabs) | `C/StudioFrame.tsx:307` | missing | — |
| Upload button in the rail (`video.upload` + `upload`) | `C/StudioFrame.tsx:224` | done (Upload page) | — |
| Go live button in the rail (`live.manage` + `live`) | `C/StudioFrame.tsx:232` | missing (Live page only) | — |
| Channel switcher: channels with check mark, keeps the same page | `C/StudioFrame.tsx:109` | done (identity menu) | — |
| Switcher: View channel | `C/StudioFrame.tsx:125` | missing | opens the public channel |
| Switcher: Create channel | `C/StudioFrame.tsx:131` | missing | `POST /api/channels` |
| Switcher: Leave this channel (non-owners, confirm) | `C/StudioFrame.tsx:137` | missing | `DELETE /api/channels/:id/members/:userId` |
| Hidden-by-moderation banner | `C/StudioFrame.tsx:304` | missing | channel `isHidden` |
| No channel yet: create the first channel (`createChannel`), creator terms | `C/StudioNoChannel.tsx` | partial: NoChannel state with Retry, no create form | `POST /api/channels` |
| Write article / My articles (scholars, CMS SSO) | `C/StudioFrame.tsx:160,240` | missing | CMS URL |
| Header, language, theme, account controls | shared header | done (identical across apps; not changed by parity work) | — |

## 2. Dashboard (`R/dashboard`, `C/dashboard/StudioDashboard.tsx`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Dashboard page (needs `video.view_private` or `comment.moderate`; others open their first section) | `R/dashboard/page.tsx:13` | missing | — |
| Welcome state (no content, uploads on): Upload your first video | `StudioDashboard.tsx:307` | missing | `GET /api/channels/:id/content/summary` |
| Needs attention: Failed and Processing counts linking to Videos tabs | `:354` | missing | `GET /api/channels/:id/content/summary` |
| Recent uploads (4 newest with status chips) | `:368` | missing | `GET /api/channels/:id/content?status=…&limit=4&sort=newest` |
| Latest video: views, likes, comments, 28-day watch time | `:388` | missing | `GET /api/analytics/videos/:id` |
| Comments awaiting review (3 held + total) | `:201` | missing | `GET /api/channels/:id/comments?tab=held&limit=3` |
| Drafts and scheduled (3 drafts, next 3 scheduled) | `:414` | missing | `…/content?status=drafts`, `…?status=scheduled` |
| Channel totals with 28-day change | `:451` | missing | `GET /api/analytics/channels/:id` (two periods) |
| Recent comments + held count + See all | `C/dashboard/RecentComments.tsx` | missing | `GET /api/channels/:id/comments/summary` |
| Quick links: Upload, Go live, New post, Customize | `:166` | missing | — |
| Invite welcome banner | `components/onboarding/InviteWelcome.tsx` | missing | — |
| Studio apps card | `:242` | n/a on desktop (it advertises the desktop app) | — |
| Per-card error with Try again | `:110` | missing | — |

## 3. Content → Videos (`R/content/videos`, `C/videos/VideosTab.tsx`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Status tabs with counts: Published, Scheduled, Drafts, Processing, In review, Not approved, Failed | `VideosTab.tsx:375` | partial: Failed (FIX); the rest missing | `GET /api/channels/:id/content/summary` |
| Needs update / Needs re-upload lists **(FIX)** | — | FIX | `…/content?status=` |
| Recently deleted tab (`video.delete`): restore, delete permanently (type DELETE) | `C/videos/DeletedVideos.tsx` | done (Recently deleted card; Delete permanently confirm, no typed word) | `GET …/content/deleted`, `POST /api/videos/bulk-restore`, `POST /api/videos/bulk-purge` |
| Paging: 30 per page, Load more **(FIX)** | `:663` | FIX | `GET /api/channels/:id/content?cursor&limit=30` |
| Search (300 ms) | `:406` | done (live suggestions) | `…/content?q=` |
| Filters: Visibility (All/Public/Private) | `:425` | done | `…&visibility=` |
| Filters: Type (Videos/Shorts), Duration (<4, 4–20, >20 min), Category, Language | `:425-453` | missing | `…&type=&duration=&category=&language=` |
| Sort: Newest, Oldest, Most viewed, Title | `:454` | missing | `…&sort=` |
| Clear filters; filtered empty state | `:467`, `:528` | missing | — |
| Has title suggestion filter; Select all with suggestions | `:459` | missing | `…&hasTitleSuggestion=true` |
| Scheduled: list / calendar (month, week, day) | `:471`, `:548` | missing | `…?status=scheduled&limit=100` |
| Columns: Video, Date, Views, Comments, Likes, Actions; badges (Private, Unlisted, Live, Short, Premiere), failure reason, review line | `:557-619` | partial: card grid with visibility/status pill, views, date, category; no comments/likes, Unlisted, Short, Live, Premiere, review line | list payload |
| Row: Edit details | `lib/studio/videos.ts:74` | done (dialog; see §4 for missing fields) | `PUT /api/videos/:id` |
| Row: View on site, Analytics, Copy link | `videos.ts:74` | missing | short link in payload |
| Row: Publish now, Cancel schedule, Reschedule, Try publishing again | `videos.ts:74` | missing | `POST /api/videos/:id/publish-now`, `DELETE /api/videos/:id/schedule`, `POST /api/videos/:id/schedule` |
| Row: Process again (queued job, cooldown/limits) | `videos.ts:74` | partial **(FIX)** surfaces Failed; reprocess action missing | `POST /api/channels/:id/content/reprocess {videoId}` |
| Row: Upload again | `videos.ts:74` | missing | `/upload?resume=:id` (tus resume) |
| Row: Appeal (2000 chars), Check again after editing | `C/videos/ReviewStatus.tsx:50` | missing | `POST /api/videos/:id/review/appeal`, `POST /api/videos/:id/review/resubmit` |
| Row: Delete (confirm) | `videos.ts:74` | done | `POST /api/videos/bulk-delete` |
| Process all failed again (queued, whole channel, outcomes queued/cooldown/team_review/upload_again) | `:297`, `:704` | missing | `POST /api/channels/:id/content/reprocess {all,cursor}` |
| Failed/Processing tabs refresh every 15 s | `VideosTab.tsx` | missing | — |
| Select all on page; Select all {count} matching | `:561`, `:500` | partial: select all on page | `…/content?limit=100` pages |
| Bulk Edit: titles (rename with numbering), description (append/prepend/replace), category, language, visibility, playlists add/remove, tags add/remove/replace, schedule, comments; Stop; retry failures; Undo 24 h | `components/bulkEdit/BulkEditPanel.tsx` | partial: visibility, category, language, add/remove tags | `PATCH /api/videos/bulk` (operationId), `POST /api/videos/bulk/undo` |
| Bulk Replace titles with suggestions (job: preview, apply, progress, per-video Undo, Retry) | `C/videos/BulkCaptionTitleDialog.tsx` | missing | `POST /api/videos/bulk/caption-titles` (preview/apply/status/retry/undo) |
| Bulk Add to playlist (+ create) | `AddToPlaylistDialog` | partial: existing playlists only | `POST /api/playlists/:id/videos/bulk`, `POST /api/playlists` |
| Bulk Schedule (`bulkSchedule`): first time + minutes between | `C/videos/BulkDialogs.tsx:20` | missing (upload-time "every N hours" only) | `POST /api/videos/bulk-schedule` |
| Bulk Delete (confirm) | `:500` | done | `POST /api/videos/bulk-delete` |
| Terms-refused notice with review link | `:370` | missing | — |

## 4. Content → Videos → edit, titles, analytics

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Full editor page with sticky Save / Back to videos and unsaved-changes guard | `components/videoEdit/index.tsx:410` | partial: modal dialog (title, description, category, language, visibility, tags) | `GET /api/videos/:id?for=edit`, `PUT /api/videos/:id` |
| Bilingual title and description (en + ar fields) | `:446-504` | missing (one title/description) | `PUT /api/videos/:id {titleLocalized, descriptionLocalized}` |
| Inline Translate (`inlineTranslate`) | `:446` | missing | `POST /api/translate` |
| Caption title suggestion: Accept / Dismiss / Suggest | `:436` | missing | `GET/POST/PUT/DELETE /api/videos/:id/captions/title-suggestion` |
| Thumbnail pick and upload | `:508` | missing | `POST /api/videos/:id/thumbnail` |
| Tags with autocomplete | `:521` | partial: plain comma list | channel videos |
| Category with AI suggestion (`aiCategorySuggest`) | `:571` | partial: no suggestion | `POST/GET /api/videos/category-suggestions` |
| Playlists section (add/remove/create) | `:584` | missing in editor | `POST /api/playlists/:id/videos`, `DELETE /api/playlists/:id/videos/:videoId` |
| Privacy: Public / Unlisted / Private; premiere hold notice | `:593` | partial: no Unlisted | `PUT /api/videos/:id` |
| Comments: On / Hold all for review / Off | `:626` | missing | `PUT /api/videos/:id` |
| Offline downloads (`offlineDownloads`) | `:650` | missing | `PUT /api/videos/:id` |
| Format: Short / video | `:673` | missing | `PUT /api/videos/:id` |
| Schedule section (set, change, cancel, publish now) | `:681` | partial: at upload only | `GET/POST/PUT/DELETE /api/videos/:id/schedule`, `POST …/publish-now` |
| Subtitles: upload file, list, delete, set default | `:697` | missing (drafts editor exists on Captions) | `GET/POST /api/videos/:id/subtitles`, `GET/DELETE …/:lang`, `PUT …/:lang/default` |
| Caption drafts, transcribe job, publish | caption drafts panel | done (Captions page) | `/api/videos/:id/captions/*` |
| Caption translate jobs (`captionsTranslate`) | caption drafts panel | missing | `POST /api/videos/:id/captions/translations` |
| Use the review transcript (queued claim) | caption drafts panel | done (claim lines) | `POST /api/videos/:id/review/transcript/claim` |
| Audio tracks (`audioTracks`): add, rename, delete, retry, detect | `:706` | missing | `/api/videos/:id/audio-tracks[/:trackId[/complete|/retry]]`, `…/detect` |
| Chapters: manual, imported, edit | `:709` | missing | `GET/PUT /api/videos/:id/chapters` |
| Processing notice: queued/underway, failed reason, Process again / Upload again | `C/editor/StudioProcessingNotice.tsx` | missing | `POST /api/channels/:id/content/reprocess` |
| Share kit: post text, link, thumbnail, vertical clip | `C/social/ShareKit.tsx` | missing | `GET /api/social/channel/:id/share-kit/:videoId` |
| Titles and lower thirds editor with brand kit, undo/redo | `C/editor/StudioTitlesEditor.tsx` | done (Editor page, local) | local EDL |
| Clip timeline: split, join, remove, trim, move, cut range, append channel video | `C/editor/StudioTimeline.tsx` | partial: all but cut range and append a channel video (local files only) | `GET /api/studio/projects/:videoId/sources/:sourceId` |
| Save project to server (revision check) | `StudioTitlesEditor.tsx:476` | missing (local project files) | `GET/PUT /api/studio/projects/:videoId` |
| Export MP4 on the server (queued, progress), Download | `:479` | partial: local export | `POST/GET /api/studio/projects/:videoId/exports[/:id[/download]]` |
| Publish export: Replace this video's media / Save as a new video / Restore original media (queued) | `:480` | partial: upload export as new video only | `POST/GET …/exports/:id/publish {mode}` |
| Caption timing review notice + Dismiss | `:390` | missing | `DELETE /api/studio/projects/:videoId/caption-timing-review` |
| Per-video analytics page: 5 tiles, views per day, retention, traffic sources, where viewers watch | `C/analytics/VideoAnalytics.tsx` | partial: Reports scope = one video (tiles, daily, retention, CSV); no traffic sources / where viewers watch; picker limited to 50 videos | `GET /api/analytics/videos/:id`, `…/retention` |

## 5. Content → Live (`C/live/*`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Quota line (owner) | `C/live/LiveQuota.tsx` | done | `GET /api/me/creator` |
| New live stream: title, description, private | `LiveTab.tsx:161` | done | `POST /api/live-streams` |
| Start date/time (`liveReminders`/`liveEvents`), Event type (`liveEvents`) | `C/live/StartFields.tsx` | missing | `POST /api/live-streams {scheduledStartTime, eventType}` |
| Chat options at creation (live chat, replay, subscribers only, slow mode, hold) | `C/live/LiveOptionsFields.tsx` | partial: chat settings card after creation | `POST /api/live-streams {chat}` |
| Premiere: pick a private/draft video, title, start, Schedule premiere | `C/live/PremiereForm.tsx` | missing | `POST /api/videos/:videoId/premiere` |
| Premiere management: Start now, Show another video, Cancel, End; reminder count | `C/live/PremiereManage.tsx` | missing | `POST …/start`, `POST …/end`, `PATCH /api/live-streams/:id`, `PATCH …/premiere` |
| Streams list, status, Delete (confirm), Load more | `LiveTab.tsx:214` | done | `GET/DELETE /api/live-streams` |
| Row Watch / Open watch page | `LiveTab.tsx:229` | missing | public URL |
| Go live, End stream, health (5 s), recording ready | `C/live/GoLive.tsx` | done | `…/start`, `…/end`, `…/state` |
| Encoder: server URL, key (reveal/copy), ffmpeg, OBS export | `GoLive.tsx:314` | done (+ OBS export) | `GET …/ingest` |
| Held chat review, chat moderation, chat settings | `C/live/HeldReview.tsx`, `LiveSettings.tsx` | done | `/chat/*` |
| Edit start time / event of a scheduled stream | `C/live/LiveSettings.tsx` | missing | `PATCH /api/live-streams/:id` |

## 6. Content → Move from YouTube (`C/youtube/*`, feature `youtubeImport`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| 5-step wizard: Connect (Google OAuth, captions toggle), Choose (videos/playlists, visibility), Takeout files, Check matches, Import | `C/youtube/YoutubeImportTab.tsx` | missing | `GET /api/youtube-import/status`, `POST /api/youtube-import/oauth/start|finish`, `PUT …/:id/selection`, `PUT …/:id/matches`, `POST …/:id/start` |
| Import progress per item (upload %, processing, needs file), Try again, Cancel | `C/youtube/ImportStep.tsx` | missing | `GET /api/youtube-import/:id`, `POST …/items/:itemId/retry`, `POST …/cancel`, tus uploads |
| Done: link-back lines + CSV | `ImportStep.tsx:108` | missing | `GET /api/youtube-import/:id/link-back.csv` |

## 7. Content → Posts (`C/posts/*`, `post.manage`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Posts list: Published / Scheduled tabs, search, type filter, View / Edit / Delete (Undo) / Publish now | `C/posts/PostsTab.tsx` | missing | `GET /api/community/channels/:id/posts`, `DELETE …/posts/:postId`, `POST …/restore`, `PUT …/posts/:postId {publishNow}` |
| New / edit post: Text, Image (1–10), Poll, Quiz, Video, GIF, Article, Link, Cards (designed card job) | `C/posts/PostForm.tsx` | missing | `POST/PUT /api/community/channels/:id/posts[/:postId]`, `POST /api/community/media/upload/images|gif`, `POST /api/community/media/link-preview`, `/api/community/channels/:id/cards` |
| Post settings: schedule, language, visibility (Public / Subscribers / Members), allow comments | `PostForm.tsx:547` | missing | same |

## 8. Analytics (`C/analytics/ChannelAnalytics.tsx`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Page shown when allowed **(FIX: Analytics hidden)** | — | FIX | — |
| Range: 7, 28, 90, 365 days, All time | `:144` | partial: 7/28/90 (Reports adds 365); no All time | `dateFrom/dateTo/tz` |
| Tiles with % change: Views, Watch time, Average view duration, Likes, Comments, New subscribers | `:165` | partial: no % change, no Average view duration | `GET /api/analytics/channels/:id` (two periods) |
| Metric switcher + daily chart + Show as table | `:176` | done (Views / Watch hours; table) | same |
| Traffic sources, top external sites | `parts.tsx:26` | missing | same (`traffic`) |
| Where viewers watch: app/site, device, country, campaign | `parts.tsx:86` | missing | same |
| Top content: sortable Views / Watch time / Avg view duration, Load more, opens video analytics | `:216` | partial: top videos by views, no sort/paging/link | `GET /api/channels/:id/analytics/top-content?sort&cursor` |
| "Updated {time}" note; per-section errors with one retry | `parts.tsx:133` | missing | — |
| CSV exports (daily, videos, retention) | — | desktop-only extra (Reports) | — |

## 9. Comments (`C/comments/CommentsTab.tsx`, `comment.moderate`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Inbox / Held for review / Removed | `:208` | missing | `GET /api/channels/:id/comments?tab=` |
| Search (300 ms), No reply from the channel, Has a link, Only comments on this | `:226-264` | missing | `…&q=&noReply=1&hasLink=1&target=` |
| Indexing notice | `:266` | missing | `indexing` flag |
| Row: author, time, Pinned, Hearted, Video/Post chip with title, replies, held by site moderation, removed by | `:395` | missing | — |
| Approve, Remove (confirm), Restore, Reply as the channel (`channel.speak`) | `:464`, `:524` | missing | `POST /api/channels/:id/comments/bulk`, `POST /api/videos/:id/comments`, `POST /api/community/channels/:id/posts/:postId/comments` |
| More: Pin/Unpin, Heart/Remove heart, Hold for review, Only this, Report, Block (confirm) | `:486` | missing | bulk route, `POST /api/moderation/reports`, `POST /api/channels/:id/blocks` |
| Bulk Approve / Remove / Restore (≤ 50) with result counts | `:275` | missing | `POST /api/channels/:id/comments/bulk` |
| Blocked people dialog with Unblock | `:579` | missing | `GET /api/channels/:id/blocks`, `DELETE …/blocks/:userId` |
| Show more (20 per page) | `:347` | missing | `…&cursor=` |

## 10. Playlists (`components/PlaylistManager`, `components/playlists/*`, `playlist.manage`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| List: search, cover, count, visibility, order summary, Edit / View / Delete (confirm), Show more | `PlaylistManager/index.tsx` | missing | `GET /api/playlists?channelId&q&cursor`, `DELETE /api/playlists/:id` |
| New playlist: names en/ar (+ Translate), descriptions en/ar, Public / Unlisted / Private, order (manual / automatic by field + direction), video picker (search, Videos/Shorts, paging), reorder tray | `NewPlaylistPage.tsx`, `CreatePlaylistForm.tsx` | partial: create with names (public only) at upload | `POST /api/playlists`, `GET /api/videos?channelId&format&q&cursor` |
| > 200 videos as a queued job with progress, Retry | `BulkAddNotice.tsx` | missing | `GET /api/playlists/:id/jobs/:jobId`, `POST …/jobs/:jobId/retry`, `POST …/videos/bulk` |
| Editor: details, cover (first video or chosen), order, drag reorder, move up/down, remove, add videos | `PlaylistEditor.tsx` | missing (`UpdatePlaylistAsync` unused) | `GET /api/playlists/:id/items`, `PATCH /api/playlists/:id`, `PUT …/videos/order`, `POST …/videos/remove` |

## 11. Customization

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Profile: banner and avatar (crop, change, remove) | `C/customisation/ProfileTab.tsx:106` | missing | `PUT /api/channels/:id/avatar`, `PUT /api/channels/:id/cover`, `PUT /api/channels/:id` |
| Profile: name and description en/ar, @handle with live availability (`channel.handle`) | `:150-179` | missing | `GET /api/channels/handles/:handle/availability`, `PUT /api/channels/:id` |
| Profile: links (≤ 10), contact email, location | `components/settings/ChannelAboutInlineFields.tsx` | missing | `PUT /api/channels/:id` |
| Profile: default offline downloads (`offlineDownloads`) | `:346` | missing | `PUT /api/channels/:id` |
| Profile: translation settings (Quran edition per language, viewer translated titles) | `components/settings/ChannelTranslationSettings.tsx` | missing | `GET/PUT /api/channels/:id/translation-settings`, `/api/channels/:id/quran-translations[/:lang]` |
| Profile: unsaved bar (count, Save, Discard, View channel) | `:371` | missing | — |
| Layout → Sections: list, reorder, publish order, add (13 types), edit, delete | `C/customisation/SectionsView.tsx` | missing | `GET /api/channels/:id/sections/populated`, `PATCH …/sections/reorder`, `POST/PUT/DELETE …/sections[/:sid]` |
| Layout → Tabs: reorder, show/hide, default, Save | `C/customisation/TabsView.tsx` | missing | `GET/PUT /api/channels/:id/tabs` |
| Design (`channel.design`): theme, light/dark modes, theme colour, home layout blocks, fonts, autosaved draft with Undo, Publish and Restore as jobs, history; upgrade page without tier | `C/customisation/design/DesignTab.tsx` | missing | `GET/PUT /api/channels/:id/design/draft`, `POST …/design/publish|restore`, `GET …/design/jobs/:jobId` |

## 12. Social (`C/social/*`, feature `socialAutopost`, `channel.edit`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Connected accounts: connect X / Telegram / Bluesky / Mastodon, Telegram code, status, Posts in language, rules per event, Reconnect, Disconnect | `SocialAccounts.tsx` | missing | `GET /api/social/channel/:ch`, `POST …/connect`, `POST …/connect/confirm`, `GET …/telegram/:code`, `PATCH/DELETE …/accounts/:id` |
| Post text templates (event × en/ar, chips, preview, Use the default) | `SocialTemplates.tsx` | missing | `PUT …/templates` |
| Recent posts with Try again / Post as a link instead (queued) | `SocialDeliveries.tsx` | missing | `POST …/deliveries/:id/retry` |
| Scheduler tools: RSS feeds + Copy | `SocialFeeds.tsx` | missing | overview |
| Webhooks: add (secret shown once), enable, Send test, New secret, Remove | `SocialWebhooks.tsx` | missing | `POST/PATCH/DELETE …/webhooks[/:id]`, `…/test`, `…/secret` |

## 13. Site (`C/site/*`, feature `site`, `channel.edit`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Settings: status, checklist, theme, name en/ar, logo, favicon, languages, menu editor, about en/ar, home page, SEO, redirects, Save (ETag), Preview | `SiteSettingsEditor.tsx` | missing | `GET/PUT /api/sites/channel/:id`, `POST …/preview`, `POST /api/community/media/upload/images` |
| Pages list and New page | `SitePages.tsx` | missing | `GET/POST /api/sites/channel/:id/pages` |
| Page editor: title/slug/description per language, 8 block types, versions + Restore, Save, Publish / Back to draft, Preview, Delete | `SitePageEditor.tsx` | missing | `GET/PUT/DELETE …/pages/:pageId`, `POST …/pages/:pageId/restore` |
| Domains (`siteDomains`): list, main address, add, DNS records, Check now (30 s), Remove | `SiteDomains.tsx` | missing | `/api/studio/site-domains/:ch` (web proxy to admin-api; desktop needs a videos-api route) |

## 14. Settings

| Feature | Web location | Desktop | API |
|---|---|---|---|
| General: ownership card | `C/settings/GeneralTab.tsx:73` | missing | `GET /api/channels/:id/members` |
| General: Move channel (owner + `channelMove`) | `:81` | missing | move page |
| General: upload limits (tier, per hour/day) | `:100` | missing | creator tier (`GET /api/me/creator`) |
| General: upload defaults (templates) | `:104` | missing | `GET/PUT /api/upload-defaults` |
| General: Delete channel (type the name; new main channel) | `DeleteChannelDialog.tsx` | missing | `DELETE /api/channels/:id?newMainChannelId=` |
| Permissions → Team: invite by email/@handle with role, members with role change and Remove, pending invites with Cancel, Leave | `components/ChannelTeam/index.tsx` | missing | `POST /api/channels/:id/invites`, `GET /api/channels/:id/members`, `PUT/DELETE …/members/:userId`, `DELETE …/invites/:inviteId`, `GET /api/search/suggestions?types=channel` |
| Permissions → Activity (audit log, Show more) | `TeamActivity.tsx` | missing | `GET /api/channels/:id/audit?cursor` |
| Brand kit: names, colours, logo/intro/outro, lower third, position, watermark, preview, Save | `C/brand/BrandStudio.tsx` | done (Channels and brand) | `GET/PUT /api/studio/brand-kit` |
| Shared files: add, download, remove, quota | `BrandStudio.tsx:278` | partial: no Download | `GET/POST/DELETE /api/studio/assets[/:id]` |
| Studio app settings (theme, language, accounts, crash reports, diagnostics, passkeys, watched folder) | — | desktop-only (kept) | — |

## 15. Upload (`app/[locale]/upload`, `components/videoUpload/*`)

| Feature | Web location | Desktop | API |
|---|---|---|---|
| Upload crash **(FIX)** | — | FIX | — |
| Batch upload with Set values (title pattern, description, category, language, visibility, playlists, tags, schedule) | `BatchSetValuesPanel.tsx` | done (Set for all; folders, watch folder) | `POST /api/videos/upload/batch/initiate`, tus |
| Per-file title | `BatchUploadQueue.tsx` | done | — |
| Bilingual title/description per file (en + ar) | `videoUpload/index.tsx:899` | missing | initiate `titleLocalized` |
| Template selector (upload defaults) | `TemplateSelector.tsx` | missing | `GET /api/upload-defaults` |
| Category AI suggestion | `index.tsx:177` | missing | `/api/videos/category-suggestions` |
| Format: auto / Short / video | `:1029` | missing | initiate `format` |
| Visibility: Unlisted; Save as draft | `:1039` | partial: Private / Public / Scheduled | initiate |
| Thumbnail: frame or custom image | `ThumbnailUploadSection.tsx` | missing | initiate `thumbnail` |
| Comments setting in Set values | `BatchSetValuesPanel.tsx` | missing | initiate |
| Pause / Resume / Cancel / Retry, progress | `:820` | done | tus |
| Playlist adds queued after upload | `upload-playlists-client.ts` | done (client) | `POST /api/playlists/upload-adds` |

## 16. Desktop-only pages (kept)

Captions page (on-device whisper, cue editor), Reports (CSV exports), Encode (hardware pre-encode), Editor (local
timeline and titles), the watch folder, OBS export. Their remaining gaps found during the inventory: Encode has no
Add / Pause / Cancel in the UI; downloaded caption models can't be removed; the Captions and Reports video pickers
stop at the first 50 videos. These are built with the parity work.

## Build order (one PR per area, off `origin/main`)

1. Comments (§9) and the comment cards on the Dashboard.
2. Shell and nav parity (§1): web order and labels, section tabs, channel switcher actions, capability gating.
3. Dashboard (§2).
4. Videos list parity (§3) after STUDIO-DESK-FIX merges: tabs, filters, sort, row actions, process all failed, bulk schedule, bulk edit fields, replace titles job, calendar.
5. Video editor parity (§4).
6. Playlists (§10).
7. Analytics parity (§8) and per-video analytics.
8. Settings → General and Permissions (§14).
9. Posts (§7).
10. Live premieres and scheduling (§5).
11. Customization: Profile, Layout, Design (§11).
12. Social (§12).
13. Site (§13).
14. Move from YouTube (§6).
15. Upload parity (§15) and desktop-only gaps (§16).

Heavy actions use the server's queued jobs (reprocess, caption titles, playlist adds over 200, design publish and
restore, social retries, YouTube import, exports) and show per-job state, reason and Retry; the server flags
failures to admin. Desktop adds no client-side loops.
