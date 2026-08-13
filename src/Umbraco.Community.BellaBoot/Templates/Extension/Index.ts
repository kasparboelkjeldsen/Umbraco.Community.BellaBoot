import type { UmbEntryPointOnInit } from '@umbraco-cms/backoffice/extension-api';
import type { ManifestSection, ManifestSectionView } from '@umbraco-cms/backoffice/section';

const section: ManifestSection = {
    type: 'section',
    alias: '{name}.Section',
    name: '{name} Section',
    meta: {
        label: '{name}',
        pathname: '{el}',
    },
};

const sectionView: ManifestSectionView = {
    type: 'sectionView',
    alias: '{name}.SectionView',
    name: '{name} Section View',
    elementName: '{el}-section-view',
    js: () => import('./elements/section-view.ts'),
    meta: {
        label: '{name}',
        pathname: 'overview',
        icon: 'icon-box',
    },
    conditions: [
        {
            alias: 'Umb.Condition.SectionAlias',
            match: '{name}.Section',
        },
    ],
};

export const onInit: UmbEntryPointOnInit = (_host, extensionRegistry) => {
    extensionRegistry.register(section);
    extensionRegistry.register(sectionView);
};
