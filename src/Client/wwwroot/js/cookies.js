// Reads a script-visible cookie. Used only for the XSRF-TOKEN request token; auth cookies are HttpOnly.
export function getCookie(name) {
    const prefix = name + "=";
    const match = document.cookie.split("; ").find(c => c.startsWith(prefix));
    return match ? decodeURIComponent(match.substring(prefix.length)) : null;
}
