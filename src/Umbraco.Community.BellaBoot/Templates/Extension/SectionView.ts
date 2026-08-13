import { UmbElementMixin } from '@umbraco-cms/backoffice/element-api';
import { UMB_AUTH_CONTEXT } from '@umbraco-cms/backoffice/auth';
import { html, LitElement } from 'lit';
import { customElement, state } from 'lit/decorators.js';

// Calls the example endpoint with plain fetch. Run `bellaboot generate` against a live
// instance to create a typed client in src/api/ and use that instead.
@customElement('{el}-section-view')
export class SectionView extends UmbElementMixin(LitElement) {
    @state()
    private _apiResult = 'loading…';

    constructor() {
        super();
        this.consumeContext(UMB_AUTH_CONTEXT, async (auth) => {
            if (!auth) return;
            const token = await auth.getLatestToken();
            const response = await fetch('/api/v1/{namelower}/example', {
                headers: { Authorization: `Bearer ${token}` },
            });
            this._apiResult = await response.json();
        });
    }

    render() {
        return html`
            <uui-box headline="{name}">
                <p>Backend says: <strong>${this._apiResult}</strong></p>
            </uui-box>
        `;
    }
}

export default SectionView;

declare global {
    interface HTMLElementTagNameMap {
        '{el}-section-view': SectionView;
    }
}
