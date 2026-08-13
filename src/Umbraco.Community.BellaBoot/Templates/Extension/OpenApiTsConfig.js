import { defineConfig } from '@hey-api/openapi-ts';

// SWAGGER_URL is set automatically by `bellaboot generate` and `bellaboot dev`.
// For manual runs, replace the fallback with your running instance's swagger URL.
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';

export default defineConfig({
    input: process.env.SWAGGER_URL ?? 'https://localhost:44300/umbraco/swagger/{name}-api-v1/swagger.json',
    output: 'src/api',
    plugins: ['@hey-api/client-fetch'],
});
