import { describe, expect, it } from "vitest";
import sodium from "libsodium-wrappers-sumo";
import { encryptForGitHub, validateOpenAiApiKey } from "./github-secrets.js";

describe("GitHub Actions secret encryption", () => {
  it("encrypts a key so only the GitHub private key can decrypt it", async () => {
    await sodium.ready;
    const pair = sodium.crypto_box_keypair();
    const publicKey = sodium.to_base64(pair.publicKey, sodium.base64_variants.ORIGINAL);
    const secret = "sk-proj-test-key-value-1234567890";
    const encrypted = await encryptForGitHub(publicKey, secret);
    const plaintext = sodium.crypto_box_seal_open(
      sodium.from_base64(encrypted, sodium.base64_variants.ORIGINAL),
      pair.publicKey,
      pair.privateKey
    );
    expect(sodium.to_string(plaintext)).toBe(secret);
    expect(encrypted).not.toContain(secret);
  });

  it("rejects invalid GitHub public key lengths", async () => {
    await expect(encryptForGitHub("AQ==", "sk-test-key-value-1234567890")).rejects.toThrow();
  });
});

describe("OpenAI API key validation", () => {
  it("accepts project and legacy secret key formats", () => {
    expect(() => validateOpenAiApiKey("sk-proj-abcdefghijklmnopqrstuvwxyz123456")).not.toThrow();
    expect(() => validateOpenAiApiKey("sk-abcdefghijklmnopqrstuvwxyz123456")).not.toThrow();
  });

  it("rejects malformed or oversized values", () => {
    expect(() => validateOpenAiApiKey("not-a-key")).toThrow();
    expect(() => validateOpenAiApiKey("sk-with spaces and newline")).toThrow();
    expect(() => validateOpenAiApiKey(`sk-${"a".repeat(600)}`)).toThrow();
  });
});