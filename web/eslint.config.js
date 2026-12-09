// @ts-check
const eslint = require('@eslint/js');
const { defineConfig } = require('eslint/config');
const tseslint = require('typescript-eslint');
const angular = require('angular-eslint');

module.exports = defineConfig([
  { ignores: ['dist/', '.angular/', 'src/app/core/api/schema.d.ts'] },
  {
    files: ['**/*.ts'],
    extends: [
      eslint.configs.recommended,
      tseslint.configs.recommended,
      tseslint.configs.stylistic,
      angular.configs.tsRecommended,
    ],
    processor: angular.processInlineTemplates,
    rules: {
      '@angular-eslint/directive-selector': [
        'error',
        { type: 'attribute', prefix: 'th', style: 'camelCase' },
      ],
      '@angular-eslint/component-selector': [
        'error',
        { type: 'element', prefix: ['th', 'app'], style: 'kebab-case' },
      ],
      // Patient data must never reach the console (CONTRIBUTING.md: no identifiers in logs).
      'no-console': 'error',
    },
  },
  {
    files: ['**/*.spec.ts', 'src/app/core/sync/testing.ts'],
    rules: { '@typescript-eslint/no-non-null-assertion': 'off' },
  },
  {
    // Board and wall tests count arrivals back from one fixed noon (e2e/clock.ts), never the real clock: a token from an
    // earlier IST day shows its date (ADR 0024 §4), so real-clock fixtures broke when CI ran just after midnight IST.
    files: [
      'e2e/wall-board-data.ts',
      'e2e/wb-*.e2e.ts',
      'e2e/s5-*.e2e.ts',
      'e2e/roles.e2e.ts',
      'e2e/layout.e2e.ts',
      'e2e/board-shots.e2e.ts',
      'e2e/frame-shots.e2e.ts',
      'e2e/wall-signin-shots.e2e.ts',
    ],
    rules: {
      'no-restricted-syntax': [
        'error',
        {
          selector: "MemberExpression[object.name='Date'][property.name='now']",
          message: 'Use NOW, ago() or inMin() from e2e/clock.ts, and startClock(page).',
        },
        {
          selector: "NewExpression[callee.name='Date'][arguments.length=0]",
          message: 'Use NOW, ago() or inMin() from e2e/clock.ts, and startClock(page).',
        },
      ],
    },
  },
  {
    files: ['**/*.html'],
    extends: [angular.configs.templateRecommended, angular.configs.templateAccessibility],
  },
]);
