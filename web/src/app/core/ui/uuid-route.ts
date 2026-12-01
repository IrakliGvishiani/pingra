import { UrlMatchResult, UrlSegment } from '@angular/router';

const UUID = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

/** :id, or for example :id/edit. Only a UUID is an id, so every other path falls through to "not found". */
export const uuidRoute =
  (suffix?: string) =>
  (segments: UrlSegment[]): UrlMatchResult | null => {
    const [id, action] = segments;
    return segments.length === (suffix ? 2 : 1) && UUID.test(id.path) && action?.path === suffix
      ? { consumed: segments, posParams: { id } }
      : null;
  };
