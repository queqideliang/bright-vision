import type { AssetRevisionSide, VersionDiff } from './version-diff-types.ts';

export interface ComparedFiles {
  diff: VersionDiff;
  assets: { schema: 'bright.asset-revision/1'; before: AssetRevisionSide; after: AssetRevisionSide };
}
