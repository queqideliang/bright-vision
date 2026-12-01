/** Official community distribution. Forks may change branding; preserve applicable LICENSE/NOTICE. */
export const brand = {
  name: 'BRIGHT VISION',
  nameEn: 'BRIGHT VISION',
  company: 'BRIGHT VISION',
  copyright: '© 2026 BRIGHT VISION',
  sourceLicense: 'Apache-2.0',
  subtitle: '模型查看 · 信息审核',
  subtitleEn: 'Model viewing & review',
  monogram: 'BV',
  version: '0.10.1',
};

export function brandPresentation(language: 'zh' | 'en') {
  const name = language === 'en' ? brand.nameEn : brand.name;
  return {
    name,
    title: name,
    subtitle: language === 'en' ? brand.subtitleEn : brand.subtitle,
    copyright: brand.copyright,
    licenseHeading: language === 'en' ? 'License' : '许可说明',
    licenseSummary: language === 'en'
      ? `Community source: ${brand.sourceLicense}. Third-party components retain their own licenses.`
      : `社区源码采用 ${brand.sourceLicense}；第三方组件保留各自的许可。`,
  };
}
