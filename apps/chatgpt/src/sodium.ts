import { createRequire } from "node:module";

export interface Sodium {
  ready: Promise<void>;
  base64_variants: { ORIGINAL: number };
  crypto_box_PUBLICKEYBYTES: number;
  from_base64(value: string, variant: number): Uint8Array;
  to_base64(value: Uint8Array, variant: number): string;
  from_string(value: string): Uint8Array;
  to_string(value: Uint8Array): string;
  crypto_box_seal(message: Uint8Array, publicKey: Uint8Array): Uint8Array;
  crypto_box_keypair(): { publicKey: Uint8Array; privateKey: Uint8Array };
  crypto_box_seal_open(ciphertext: Uint8Array, publicKey: Uint8Array, privateKey: Uint8Array): Uint8Array;
}

const require = createRequire(import.meta.url);
const sodium = require("libsodium-wrappers") as Sodium;
export default sodium;
