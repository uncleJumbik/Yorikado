// A token is bound to the current identity. Never persist one across login or restart.
export async function operatorPost(path, data) {
  const options = { cache: 'no-store', mode: 'same-origin', signal: AbortSignal.timeout(5000) };
  const challenge = await fetch('/api/auth/token', options);
  if (!challenge.ok) throw new Error();
  const { token } = await challenge.json();
  return fetch(path, {
    ...options, method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
    body: JSON.stringify(data)
  });
}
