import data from './block-vocabulary.json' with { type: 'json' };

export interface BlockPresetDefinition {
  readonly id: string;
  readonly name: string;
  readonly entries: readonly string[];
  readonly strongEntries: readonly string[];
}

export const blockPresets: readonly BlockPresetDefinition[] = data.presets;
