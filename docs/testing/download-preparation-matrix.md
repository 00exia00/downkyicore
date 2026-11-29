# Download preparation and admission invariants

Preparation preserves the selected media identity and content. A batch discovers
and prepares its items before admission. When sources only provide lower video
qualities, use the highest usable quality automatically without a confirmation.
Caller cancellation during preparation persists and queues no drafts.

| Boundary | Condition | Required result | Executable evidence |
| --- | --- | --- | --- |
| User space | Retired background-settings endpoint is unavailable | Do not call it; use profile `top_photo` or a local background | `UserSpacePageCoordinatorTests` |
| Bangumi metadata | `id` and compatibility `ep_id` differ | Use the real episode `id` | `BangumiEpisodeIdentityTests` |
| Bangumi extras | Section link identifies an ordinary video | Resolve ordinary-video playback, retain series cover metadata | `BangumiEpisodeIdentityTests` |
| Playback | Preferred source has requested audio, video and quality | Use it without querying the other source | `PlaybackFallbackTests` |
| Playback | Preferred source lacks an audio/video component or requested quality | Query the alternate source once; combine exact DASH descriptors when needed | `PlaybackFallbackTests` |
| Playback | Both sources offer only lower quality | Choose the highest usable quality across individual and combined sources | `PlaybackFallbackTests` |
| Playback | Preview-only or malformed response | Reject it and use a validated alternate source when available | `PlaybackFallbackTests` |
| API retry | Transient transport/server failure | At most one API retry | `PlaybackFallbackTests` |
| API retry | `-404`, authentication or permission failure | No identical retry | `PlaybackFallbackTests` |
| Playback | Caller cancels either source | Propagate cancellation; do not start another source | `PlaybackFallbackTests` |
| Transfer timeout | Address probe reports cancellation while the caller token is active | Normalize to a transport timeout; retry and switch addresses within the shared retry budget | `AriaTransportTimeoutTests` |
| Transfer timeout | Caller cancels the probe or RPC | Propagate cancellation without another attempt | `AriaTransportTimeoutTests`, `AriaClientRpcContractTests` |
| RPC timeout | HTTP client timeout is wrapped in TaskCanceledException | Preserve TimeoutException semantics for existing backend recovery | `AriaClientRpcContractTests` |
| Playback diagnostics | API rejects playback or transport times out | Log operation, API code, exception types and hashed media identity without payloads or credentials | `DownloadPlaybackDiagnosticsTests` |
| Preparation | One unavailable item/page in a collection | Skip it and continue preparing the remaining pages | `DownloadBatchPreparationTests` |
| Preparation | Only subtitles, cover or danmaku requested | Do not query media playback or require video quality | `DownloadBatchPreparationTests` |
| Batch quality | Multiple lower-quality items | Admit each at its highest available quality without a dialog | `DownloadBatchPreparationTests` |
| Batch quality | Requested quality is available alongside higher tracks | Keep the requested quality | `DownloadBatchPreparationTests` |
| Batch quality | Operation canceled during media discovery | Persist and queue no drafts | `DownloadBatchPreparationTests` |
| Duplicate identity | Same media but a different requested content selection | Do not mistake a subtitle-only request for an existing video request | `DownloadDuplicateQueryTests` searches all 32 x 32 selections |
| Duplicate identity | Audio-only or sidecar-only request | Ignore qualities and codecs of media that was not requested | `DownloadDuplicateQueryTests` |
| Duplicate admission | Concurrent equivalent requests with different output suffixes | One immediate SQLite transaction admits only one active task | `SqliteDownloadTaskStoreTests`, `DownloadTaskAdmissionServiceTests` |
| Output admission | Independent add services race for one path | Database reservation wins; the loser retries path allocation when suffixing is enabled | `DownloadTaskAdmissionServiceTests` |
| Duplicate admission | Equivalent task already exists and suffixing is disabled | Report duplicate before treating its path as an unrelated collision | `DownloadTaskAdmissionServiceTests` |
| Commit handoff | Caller cancels immediately after task persistence | Finish UI projection and queue handoff with the committed task id | `DownloadTaskAdmissionServiceTests` |

The generated content matrix includes every single-bit mutation as a rejected
duplicate match. The playback matrix varies source order, media presence and
quality, so losing the alternate-source query or treating a default empty FLAC
descriptor as a real audio track fails observable-result assertions.

These changes preserve the existing SQLite columns, task state machine,
completed-file keys, aria2 GIDs and transfer-file/resume data. The pre-existing
schema-v4 media indexes remain the lookup owner; UI collections are projections.
