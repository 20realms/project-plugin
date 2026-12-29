import sodium from "libsodium-wrappers-sumo";

/**
 * GitHub Actions secrets use libsodium sealed boxes. The plaintext key is
 * encrypted in memory and is never written to disk, Redis, logs, or a commit.
 */
export async function encryptForGitHub(publicKeyBase64: string, secret: string): Promise<string> {
  if (!publicKeyBase64 || !secret) throw new Error("A GitHub public key and secret are required.");
  await sodium.ready;
  const publicKey = sodium.from_base64(publicKeyBase64, sodium.base64_variants.ORIGINAL);
  if (publicKey.length !== sodium.crypto_box_PUBLICKEYBYTES) {
    throw new Error("GitHub returned an invalid repository public key.");
  }
  const plaintext = sodium.from_string(secret);
  const encrypted = sodium.crypto_box_seal(plaintext, publicKey);
  return sodium.to_base64(encrypted, sodium.base64_variants.ORIGINAL);
}

export function validateOpenAiApiKey(value: string): void {
  // Accept current project keys and legacy secret keys, but reject whitespace,
  // control characters, oversized values, and accidental pasted instructions.
  if (value.length < 20 || value.length > 512 || !/^sk-[A-Za-z0-9_-]+$/.test(value)) {
    throw new Error("Enter a valid OpenAI API key. The key must begin with sk- and contain only letters, numbers, underscores, or hyphens.");
  }
}