/** Only paths of this application. Everything else (other origins, scheme-relative URLs) falls back to the start page. */
export function safeReturnUrl(value: string | null | undefined): string {
  return value && /^\/(?![/\\])/.test(value) && !value.startsWith('/auth/') ? value : '/';
}
