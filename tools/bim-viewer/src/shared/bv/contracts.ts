/** Matches the private bim-models bucket limit verified read-only on 2026-11-10. */
export const BV_MAX_FILE_BYTES = 50 * 1024 * 1024;
export const BV_FORMAT = "BVZIP";
export const BV_SCHEMA = "Bright.Vision.Model/1";

export interface BvPackageMetadata {
  validation: "bv-archive-structure-v1";
  schema: typeof BV_SCHEMA;
  sha256: string;
  compressedBytes: number;
  uncompressedBytes: number;
  entries: number;
  components: number;
  geometryEncoding: string;
  parameterEncoding: string | null;
}

export class BvError extends Error {
  readonly status: number;
  constructor(message: string, status = 400) {
    super(message);
    this.name = "BvError";
    this.status = status;
  }
}

export function isOwnedStoragePath(userId: string, path: unknown): path is string {
  return typeof path === "string" && /^[0-9a-f-]{36}$/i.test(userId)
    && path.startsWith(`${userId}/`) && path.length <= 300
    && /^[a-zA-Z0-9._/-]+$/.test(path)
    && path.split("/").every(part => part !== "" && part !== "." && part !== "..");
}

export function assertBvStoragePath(userId: string, path: unknown): asserts path is string {
  if (!isOwnedStoragePath(userId, path) || !/^bv\/[0-9a-f-]{36}\.zip$/i.test(path.slice(userId.length + 1))) {
    throw new BvError("模型文件不存在或不属于当前用户", 404);
  }
}
