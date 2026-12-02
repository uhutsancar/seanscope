import { Icon } from '../../ui/Icon';
import { LINK_GROUPS, linkGroupSchema, type LinkGroup } from '../panels/settings';
import picker from '../../ui/Picker.module.css';
import styles from './LinkGroup.module.css';

const LINK_GROUP_LABELS: Record<LinkGroup, string> = {
  none: 'Bağlantısız',
  A: 'A grubu',
  B: 'B grubu',
  C: 'C grubu',
  D: 'D grubu',
};

export function LinkGroupBadge({ group }: { group: LinkGroup }) {
  return (
    <span className={styles.badge} data-group={group} title={LINK_GROUP_LABELS[group]} aria-hidden="true">
      {group === 'none' ? '' : group}
    </span>
  );
}

interface LinkGroupPickerProps {
  value: LinkGroup;
  onChange: (group: LinkGroup) => void;
}

// A native select under a custom face: keyboard, screen readers and touch get the platform control.
export function LinkGroupPicker({ value, onChange }: LinkGroupPickerProps) {
  return (
    <span className={picker.picker}>
      <LinkGroupBadge group={value} />
      {value === 'none' && <span className={picker.pickerLabel}>Bağlantı yok</span>}
      <Icon name="chevronDown" className={picker.chevron} />
      <select
        className={picker.select}
        aria-label="Bağlantı grubu"
        value={value}
        onChange={(event) => {
          onChange(linkGroupSchema.parse(event.target.value));
        }}
      >
        {LINK_GROUPS.map((group) => (
          <option key={group} value={group}>
            {LINK_GROUP_LABELS[group]}
          </option>
        ))}
      </select>
    </span>
  );
}
