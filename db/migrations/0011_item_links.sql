-- Where a link of an item came from: the site or "YouTube · channel". Filled when the item is sorted.
alter table items add column source text check (source is null or char_length(source) <= 120);
